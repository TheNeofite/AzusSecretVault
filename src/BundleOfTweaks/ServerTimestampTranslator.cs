using Dalamud.Game;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// Finds timestamp and date tokens in server notices and renders them in a target time zone.
/// Port of the upstream ServerTimestampTranslator.
/// </summary>
internal sealed class ServerTimestampTranslator
{
    public readonly record struct Replacement(int Start, int End, string Text, string Original);

    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const int MaxBindGap = 16;

    // "6:59 a.m. on Dec. 5" / "15:59 Uhr am 27. Nov." / "15h59 le 27 novembre"
    private static readonly Regex TimeBeforeDateConnector = new(@"^\s*,?\s*(?:on|am|le|den)(?:\s+the)?\s*$", Options);
    private static readonly char[] SentenceBreaks = [';', '!', '?', '。', '\n', '\r'];
    private static readonly SearchValues<char> SentenceBreakSearch = SearchValues.Create(SentenceBreaks);

    private readonly ClientLanguage _language;
    private readonly DateTimeFormatInfo _dtf;
    private readonly TimeZoneInfo _serverTz;
    private readonly Dictionary<string, int> _months;
    private readonly Dictionary<string, int> _weekdays;
    private readonly Regex _timeRegex;
    private readonly Regex _dateRegex;

    public Regex TimeZoneLabel { get; } // PST, MEZ, heure de Paris

    public ServerTimestampTranslator(ClientLanguage language, CultureInfo culture, TimeZoneInfo serverTimeZone)
    {
        ArgumentNullException.ThrowIfNull(culture);
        ArgumentNullException.ThrowIfNull(serverTimeZone);

        _language = language;
        _dtf = culture.DateTimeFormat;
        _serverTz = serverTimeZone;
        _months = BuildNameLookup(
            _dtf.MonthNames.Take(12),
            _dtf.AbbreviatedMonthNames.Take(12),
            _dtf.MonthGenitiveNames.Take(12),
            _dtf.AbbreviatedMonthGenitiveNames.Take(12));
        _weekdays = BuildNameLookup(_dtf.DayNames, _dtf.AbbreviatedDayNames);
        _timeRegex = new Regex(TimePattern(), Options);
        _dateRegex = new Regex(DatePattern(), Options);
        TimeZoneLabel = new Regex(TimeZoneLabelPattern(), Options);
    }

    public static IEnumerable<(string Text, Replacement? Replacement)> Split(
        string text,
        IReadOnlyList<Replacement> replacements,
        int start,
        int end)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(replacements);

        var pos = start;
        foreach (var replacement in replacements)
        {
            if (replacement.End <= start || replacement.Start >= end)
                continue;
            if (replacement.Start >= start)
            {
                if (replacement.Start > pos)
                    yield return (text[pos..replacement.Start], null);
                yield return (replacement.Text, replacement);
            }

            pos = Math.Min(replacement.End, end);
        }

        if (end > pos)
            yield return (text[pos..end], null);
    }

    public List<Replacement> FindReplacements(string text, DateTime utcNow, TimeZoneInfo target)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(target);

        var times = FindTimes(text);
        if (times.Count == 0)
            return [];

        var serverNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), _serverTz);
        var dates = FindDates(Mask(text, times));
        ResolveYears(dates, serverNow);
        Bind(text, times, dates);

        var converted = new List<TimeToken>();
        foreach (var time in times)
        {
            var day = time.Date?.Resolved ?? serverNow.Date;
            time.Server = day.AddHours(time.Hour).AddMinutes(time.Minute); // AddHours handles 24:00
            if (_serverTz.IsInvalidTime(time.Server)) // inside a DST gap
            {
                time.Date?.Times.Remove(time);
                continue;
            }

            time.Local = TimeZoneInfo.ConvertTime(time.Server, _serverTz, target);
            converted.Add(time);
        }

        var label = TimeZoneLabel.Match(text) is { Success: true } match ? match.Value : DefaultTimeZoneLabel;
        string Original(TimeToken time)
        {
            var timeText = text[time.Start..time.End];
            if (time.Date is not { } date)
                return $"{timeText} ({label})";
            var dateText = text[date.Start..date.End];
            return $"{(time.Start < date.Start ? JoinDateTime(timeText, dateText) : JoinDateTime(dateText, timeText))} ({label})";
        }

        var replacements = new List<Replacement>();
        foreach (var date in dates.Where(date => date.Times.Count > 0))
            replacements.Add(new(date.Start, date.End, RenderDate(date.Times[0].Local.Date, date), Original(date.Times[0])));

        foreach (var time in converted)
        {
            string rendered;
            if (time.Date is { } date)
            {
                // the date token itself shows the first bound time's date; only spell the date
                // out again if this time lands on a different day
                rendered = time.Local.Date == date.Times[0].Local.Date
                    ? RenderTime(time)
                    : JoinDateTime(RenderDate(time.Local.Date, date), RenderTime(time));
            }
            else
            {
                rendered = RenderTime(time);
                var shift = (time.Local.Date - time.Server.Date).Days;
                if (shift != 0)
                    rendered += $" ({shift:+0;-0}d)";
            }

            replacements.Add(new(time.Start, time.End, rendered, Original(time)));
        }

        replacements.Sort((a, b) => a.Start.CompareTo(b.Start));
        return replacements;
    }

    private enum Meridiem
    {
        None,
        Dotted,
        Upper,
        Lower,
        Japanese,
    }

    private sealed class TimeToken
    {
        public int Start;
        public int End;
        public int Hour;
        public int Minute;
        public bool HasMinutes;
        public bool Uhr;
        public bool Kanji;
        public bool Colon;
        public Meridiem Meridiem;
        public DateToken? Date;
        public DateTime Server;
        public DateTime Local;
    }

    private sealed class DateToken
    {
        public int Start;
        public int End;
        public int Month;
        public int Day;
        public int? Year;
        public DateTime Resolved;
        public bool Numeric;
        public bool MonthFull;
        public bool Weekday;
        public bool WeekdayFull;
        public bool Slash;
        public readonly List<TimeToken> Times = [];
    }

    private List<TimeToken> FindTimes(string text)
    {
        var list = new List<TimeToken>();
        foreach (Match match in _timeRegex.Matches(text))
        {
            int hour;
            var minute = 0;
            var hasMinutes = false;
            var meridiem = Meridiem.None;

            if (match.Groups["noon"].Success)
            {
                hour = 12;
                meridiem = Meridiem.Dotted;
            }
            else if (match.Groups["midnight"].Success)
            {
                hour = 0;
                meridiem = Meridiem.Dotted;
            }
            else
            {
                if (!TryParseDigits(match.Groups["h"].Value, out hour))
                    continue;
                if (match.Groups["min"].Success)
                {
                    if (!TryParseDigits(match.Groups["min"].Value, out minute))
                        continue;
                    hasMinutes = true;
                }
                else if (match.Groups["half"].Success)
                {
                    minute = 30;
                    hasMinutes = true;
                }

                if (match.Groups["ap"] is { Success: true, Value: var ap })
                {
                    bool pm;
                    if (ap is "午前" or "午後")
                    {
                        if (hour > 12)
                            continue;
                        pm = ap == "午後";
                        meridiem = Meridiem.Japanese;
                    }
                    else
                    {
                        if (hour is < 1 or > 12)
                            continue;
                        pm = char.ToLowerInvariant(ap[0]) == 'p';
                        meridiem = ap.Contains('.', StringComparison.Ordinal) ? Meridiem.Dotted : char.IsUpper(ap[0]) ? Meridiem.Upper : Meridiem.Lower;
                    }

                    hour = hour % 12 + (pm ? 12 : 0);
                }
            }

            if (hour > 24 || minute > 59 || (hour == 24 && minute != 0))
                continue;

            list.Add(new TimeToken
            {
                Start = match.Index,
                End = match.Index + match.Length,
                Hour = hour,
                Minute = minute,
                HasMinutes = hasMinutes,
                Meridiem = meridiem,
                Uhr = match.Groups["uhr"].Success,
                Kanji = match.Value.Contains('時', StringComparison.Ordinal),
                Colon = match.Value.Contains(':', StringComparison.Ordinal) || match.Value.Contains('：', StringComparison.Ordinal),
            });
        }

        return list;
    }

    private static string Mask(string text, List<TimeToken> times)
    {
        var chars = text.ToCharArray();
        foreach (var time in times)
            Array.Fill(chars, '\u0001', time.Start, time.End - time.Start);
        return new string(chars);
    }

    private List<DateToken> FindDates(string masked)
    {
        var list = new List<DateToken>();
        foreach (Match match in _dateRegex.Matches(masked))
        {
            int month;
            var mon = match.Groups["mon"];
            if (mon.Success)
            {
                if (!_months.TryGetValue(Normalize(mon.Value), out var index))
                    continue;
                month = index + 1;
            }
            else if (!TryParseDigits(match.Groups["m"].Value, out month))
            {
                continue;
            }

            if (!TryParseDigits(match.Groups["d"].Value, out var day))
                continue;

            int? year = TryParseDigits(match.Groups["y"].Value, out var parsedYear) ? parsedYear : null;
            // 2024: allow Feb 29 until the year is known
            if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year ?? 2024, month))
                continue;

            var weekday = match.Groups["wd"];
            list.Add(new DateToken
            {
                Start = match.Index,
                End = match.Index + match.Length,
                Month = month,
                Day = day,
                Year = year,
                Numeric = !mon.Success,
                MonthFull = mon.Success && IsFullName(mon.Value, _dtf.MonthNames),
                Weekday = weekday.Success,
                WeekdayFull = weekday.Success && IsFullName(weekday.Value, _dtf.DayNames),
                Slash = match.Groups["sep"].Value == "/",
            });
        }

        return list;
    }

    private static void ResolveYears(List<DateToken> dates, DateTime serverNow)
    {
        ArgumentNullException.ThrowIfNull(dates);

        foreach (var date in dates.ToList())
        {
            int year;
            if (date.Year is { } explicitYear)
            {
                year = explicitYear;
            }
            else if (dates.Where(other => other.Year != null).MinBy(other => Math.Abs(other.Start - date.Start)) is { } anchor)
            {
                // borrow the year from the closest dated token:
                // "Nov. 27 - Dec. 5, 2025", "Dec. 27 - Jan. 5, 2026"
                year = anchor.Year!.Value;
                var candidate = (date.Month, date.Day).CompareTo((anchor.Month, anchor.Day));
                if (anchor.Start > date.Start && candidate > 0)
                    year--;
                else if (anchor.Start < date.Start && candidate < 0)
                    year++;
            }
            else
            {
                // no year anywhere: assume the nearest occurrence around now
                year = serverNow.Year;
                if (date.Day <= DateTime.DaysInMonth(year, date.Month))
                {
                    var candidate = new DateTime(year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Unspecified);
                    if (candidate < serverNow.Date.AddDays(-90))
                        year++;
                    else if (candidate > serverNow.Date.AddDays(270))
                        year--;
                }
            }

            if (date.Day > DateTime.DaysInMonth(year, date.Month))
            {
                dates.Remove(date);
                continue;
            }

            date.Resolved = new DateTime(year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Unspecified);
        }
    }

    private void Bind(string text, List<TimeToken> times, List<DateToken> dates)
    {
        var timeBeforeDate = false; // once we've seen "time ... date" ordering, keep preferring the following date
        for (var i = 0; i < times.Count; i++)
        {
            var time = times[i];
            var previous = dates.LastOrDefault(date => date.End <= time.Start);
            var next = dates.FirstOrDefault(date => date.Start >= time.End);
            if (next != null && i + 1 < times.Count && times[i + 1].Start < next.Start)
                next = null;

            var nextGap = next != null ? CleanGap(text, time.End, next.Start) : string.Empty;

            DateToken? bound;
            if (next != null && TimeBeforeDateConnector.IsMatch(nextGap))
            {
                bound = next;
                timeBeforeDate = true;
            }
            else if (next != null && timeBeforeDate && IsShortGap(nextGap))
            {
                bound = next;
            }
            else if (previous != null)
            {
                bound = previous; // "Nov. 27 from 0:00 to 8:00" -> both use Nov. 27
            }
            else if (next != null && IsShortGap(nextGap))
            {
                bound = next;
                timeBeforeDate = true;
            }
            else
            {
                bound = null;
            }

            time.Date = bound;
            bound?.Times.Add(time);
        }
    }

    private string CleanGap(string text, int start, int end)
    {
        var gap = TimeZoneLabel.Replace(text[start..end], string.Empty);
        return gap.Replace("(", string.Empty, StringComparison.Ordinal)
            .Replace(")", string.Empty, StringComparison.Ordinal)
            .Replace("（", string.Empty, StringComparison.Ordinal)
            .Replace("）", string.Empty, StringComparison.Ordinal);
    }

    private static bool IsShortGap(string gap)
        => gap.Trim().Length <= MaxBindGap && !gap.Any(char.IsDigit) && gap.AsSpan().IndexOfAny(SentenceBreakSearch) < 0;

    private string TimePattern() => _language switch
    {
        ClientLanguage.Japanese =>
            @"(?<ap>午前|午後)?(?<![\d:：])(?:(?<h>\d{1,2})[:：](?<min>\d{2})(?!\d)|(?<h>\d{1,2})時(?:(?<min>\d{1,2})分|(?<half>半))?)",
        ClientLanguage.German =>
            @"(?<![\d:.])(?:(?<h>\d{1,2})[:.](?<min>\d{2})\s?(?<uhr>Uhr)\b|(?<h>\d{1,2}):(?<min>\d{2})(?!\d)(?:\s?(?<uhr>Uhr)\b)?|(?<h>\d{1,2})\s?(?<uhr>Uhr)\b)",
        ClientLanguage.French =>
            @"(?<![\d:.])(?:(?<h>\d{1,2})\s?h(?:\s?(?<min>\d{2}))?(?![\p{L}\d])|(?<h>\d{1,2}):(?<min>\d{2})(?!\d))",
        _ =>
            @"(?<![\d:.])(?:(?<h>\d{1,2})(?::(?<min>\d{2}))?\s?(?<ap>[ap]\.?\s?m\b\.?)|(?<h>\d{1,2}):(?<min>\d{2})(?!\d))|\b(?:12\s?)?(?:(?<noon>noon)|(?<midnight>midnight))\b",
    };

    private string DatePattern()
    {
        if (_language == ClientLanguage.Japanese)
        {
            return
                @"(?<!\d)(?:(?<y>\d{4})\s*[年/\-.]\s*)?(?<m>\d{1,2})\s*(?<sep>月|/)\s*(?<d>\d{1,2})(?:\s*日)?(?!\d)(?:\s*[（(]\s*(?<wd>[月火水木金土日])(?:曜日?)?\s*[)）])?";
        }

        var mon = $@"(?<mon>{Alternation(_months.Keys)})(?!\p{{L}})\.?";
        var wd = $@"(?:(?<wd>{Alternation(_weekdays.Keys)})(?!\p{{L}})\.?,?\s*)?";
        const string ord = @"(?:st|nd|rd|th|er)?";
        const string year = @"(?:,?\s*(?<y>\d{4})(?!\d))?";
        // both orders for every language: "Nov. 27, 2025" / "27. Nov. 2025" / "27 novembre 2025" / "27th of November"
        var textual = $@"{mon}\s*(?<d>\d{{1,2}}){ord}(?![\d\p{{L}}]){year}|(?<d>\d{{1,2}}){ord}\.?\s*(?:of\s+)?{mon}{year}";
        var numeric = _language switch
        {
            ClientLanguage.German => @"(?<d>\d{1,2})\.(?<m>\d{1,2})\.(?:\s?(?<y>\d{4})(?!\d))?",
            ClientLanguage.French => @"(?<d>\d{1,2})/(?<m>\d{1,2})(?:/(?<y>\d{4}))?(?![\d/])",
            _ => @"(?<m>\d{1,2})/(?<d>\d{1,2})(?:/(?<y>\d{4}))?(?![\d/])",
        };
        const string iso = @"(?<y>\d{4})[-/](?<m>\d{1,2})[-/](?<d>\d{1,2})(?!\d)";
        return $@"(?<![\p{{L}}\d.])(?:{iso}|{wd}(?:{textual}|{numeric}))";
    }

    // used in the "original" text when the notice itself doesn't name the zone (jp usually doesn't)
    private string DefaultTimeZoneLabel => _language switch
    {
        ClientLanguage.Japanese => "JST",
        ClientLanguage.German => "MEZ",
        ClientLanguage.French => "heure de Paris",
        _ => "PT",
    };

    private string TimeZoneLabelPattern() => _language switch
    {
        ClientLanguage.Japanese => @"\bJST\b|日本時間",
        ClientLanguage.German => @"\b(?:MEZ|MESZ|CET|CEST)\b",
        ClientLanguage.French => @"heure\s(?:normale\s|avancée\s|d['’]été\s|d['’]hiver\s)?de\sParis|\b(?:CET|CEST|HNEC|HAEC)\b",
        _ => @"\b(?:P[SD]?T|Pacific(?:\s(?:Standard|Daylight))?\sTime)\b",
    };

    private string RenderTime(TimeToken time)
    {
        var hour = time.Local.Hour;
        var minute = time.Local.Minute;
        var showMinutes = time.HasMinutes || minute != 0;

        switch (_language)
        {
            case ClientLanguage.Japanese:
                var prefix = string.Empty;
                if (time.Meridiem == Meridiem.Japanese)
                {
                    prefix = hour >= 12 ? "午後" : "午前";
                    hour %= 12;
                }

                return time.Kanji
                    ? $"{prefix}{hour}時{(showMinutes ? $"{minute}分" : string.Empty)}"
                    : $"{prefix}{hour}:{minute:00}";
            case ClientLanguage.German:
                return showMinutes ? $"{hour}:{minute:00}{(time.Uhr ? " Uhr" : string.Empty)}" : $"{hour} Uhr";
            case ClientLanguage.French:
                return time.Colon ? $"{hour}:{minute:00}" : showMinutes ? $"{hour}h{minute:00}" : $"{hour}h";
            default:
                if (time.Meridiem == Meridiem.None)
                    return $"{hour}:{minute:00}";
                var pm = hour >= 12;
                var hour12 = hour % 12 == 0 ? 12 : hour % 12;
                var meridiem = time.Meridiem switch
                {
                    Meridiem.Upper => pm ? "PM" : "AM",
                    Meridiem.Lower => pm ? "pm" : "am",
                    _ => pm ? "p.m." : "a.m.",
                };
                return showMinutes ? $"{hour12}:{minute:00} {meridiem}" : $"{hour12} {meridiem}";
        }
    }

    private string RenderDate(DateTime date, DateToken style)
    {
        var year = style.Year != null;
        var dow = (int)date.DayOfWeek;
        var month = style.MonthFull
            ? _dtf.MonthNames[date.Month - 1]
            : Abbreviate(_dtf.AbbreviatedMonthNames[date.Month - 1], _dtf.MonthNames[date.Month - 1]);
        var weekday = style.WeekdayFull ? _dtf.DayNames[dow] : Abbreviate(_dtf.AbbreviatedDayNames[dow], _dtf.DayNames[dow]);

        switch (_language)
        {
            case ClientLanguage.Japanese:
                var core = style.Slash
                    ? $"{(year ? $"{date.Year}/" : string.Empty)}{date.Month}/{date.Day}"
                    : $"{(year ? $"{date.Year}年" : string.Empty)}{date.Month}月{date.Day}日";
                return style.Weekday ? $"{core}（{_dtf.AbbreviatedDayNames[dow]}）" : core;
            case ClientLanguage.German:
                return (style.Weekday ? $"{weekday}, " : string.Empty) + (style.Numeric
                    ? $"{date.Day:00}.{date.Month:00}.{(year ? date.Year.ToString(CultureInfo.InvariantCulture) : string.Empty)}"
                    : $"{date.Day}. {month}{(year ? $" {date.Year}" : string.Empty)}");
            case ClientLanguage.French:
                return (style.Weekday ? $"{weekday} " : string.Empty) + (style.Numeric
                    ? $"{date.Day:00}/{date.Month:00}{(year ? $"/{date.Year}" : string.Empty)}"
                    : $"{(date.Day == 1 ? "1er" : date.Day.ToString(CultureInfo.InvariantCulture))} {month}{(year ? $" {date.Year}" : string.Empty)}");
            default:
                return (style.Weekday ? $"{weekday}, " : string.Empty) + (style.Numeric
                    ? $"{date.Month}/{date.Day}{(year ? $"/{date.Year}" : string.Empty)}"
                    : $"{month} {date.Day}{(year ? $", {date.Year}" : string.Empty)}");
        }
    }

    private string JoinDateTime(string date, string time)
        => _language == ClientLanguage.Japanese ? $"{date}{time}" : $"{date} {time}";

    private static string Abbreviate(string abbreviation, string full)
    {
        var trimmed = abbreviation.TrimEnd('.');
        return string.Equals(trimmed, full, StringComparison.OrdinalIgnoreCase) ? full : $"{trimmed}.";
    }

    // every unambiguous prefix (3+ chars) of each name, plus the exact names,
    // so "Sep", "Sept", "Sept." and "September" all resolve
    private static Dictionary<string, int> BuildNameLookup(params IEnumerable<string>[] nameLists)
    {
        var lookup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exact = new List<(string Name, int Index)>();

        foreach (var list in nameLists)
        {
            var index = 0;
            foreach (var raw in list)
            {
                var name = Normalize(raw);
                if (name.Length > 0)
                {
                    exact.Add((name, index));
                    for (var length = 3; length < name.Length; length++)
                    {
                        var key = name[..length];
                        if (lookup.TryGetValue(key, out var existing) && existing != index)
                            ambiguous.Add(key);
                        else
                            lookup[key] = index;
                    }
                }

                index++;
            }
        }

        foreach (var key in ambiguous)
            lookup.Remove(key);
        foreach (var (name, index) in exact)
            lookup[name] = index;
        return lookup;
    }

    private static string Alternation(IEnumerable<string> keys)
        => string.Join("|", keys.OrderByDescending(key => key.Length).Select(Regex.Escape));

    private static string Normalize(string name) => name.Trim().TrimEnd('.');

    private static bool IsFullName(string value, string[] names)
        => names.Any(name => name.Length > 0 && string.Equals(Normalize(name), Normalize(value), StringComparison.OrdinalIgnoreCase));

    private static bool TryParseDigits(string text, out int value)
    {
        value = 0;
        if (text.Length == 0)
            return false;
        foreach (var character in text)
        {
            var digit = (int)char.GetNumericValue(character);
            if (digit is < 0 or > 9)
                return false;
            value = value * 10 + digit;
        }

        return true;
    }
}

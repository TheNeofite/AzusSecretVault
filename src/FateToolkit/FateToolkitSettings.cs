using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.FateToolkit;

/// <summary>Criteria used to order the FATE list, matching the upstream enum.</summary>
internal enum FateSortCriteria
{
    HasBonusWithTwist,
    Progress,
    HasBonus,
    TimeRemainingUrgent,
    Distance,
    TimeRemaining,
    Level,
    Name,
}

/// <summary>One entry of the user-defined FATE sort order.</summary>
internal sealed class FateSortOrder
{
    public FateSortCriteria Criteria { get; set; }
    public bool Descending { get; set; }
}

/// <summary>
/// The upstream Fate Tool Kit configuration, stored in this module's isolated settings object.
/// Fields the port does not use are still imported and saved so switching between the original
/// plugin and the vault does not lose them.
/// </summary>
internal sealed class FateToolkitSettings
{
    public const string DefaultDisplayNameFormat = "[{Level}] {Name}";

    public int MaxDuration { get; set; } = 900;
    public int MinTimeRemaining { get; set; } = 120;
    public int MaxProgress { get; set; } = 90;
    public int MinLevel { get; set; } = 1;
    public int MaxLevel { get; set; } = 100;
    public string DisplayNameFormat { get; set; } = DefaultDisplayNameFormat;
    public bool SwapZones { get; set; } = true;
    public Vector4 BarColour { get; set; } = new(0.404f, 0.259f, 0.541f, 1f);
    public bool SpendGemstones { get; set; }
    public string SelectedModeId { get; set; } = FateGrindModes.NoneDisplayName;

    /// <summary>Optional BossMod preset activated while the player fights a FATE.</summary>
    public string BossModPreset { get; set; } = string.Empty;

    /// <summary>Runs the automation through clib's task engine instead of the frame loop.</summary>
    public bool UseClibEngine { get; set; }

    /// <summary>Turns BossMod's AI on while the automation runs and restores it afterwards.</summary>
    public bool EnableBossModAi { get; set; } = true;
    public Dictionary<string, HashSet<uint>> Blacklist { get; set; } = new(StringComparer.Ordinal);
    public HashSet<string> BlacklistedRules { get; set; } = new(StringComparer.Ordinal);
    public List<FateSortOrder> SortOrder { get; set; } = DefaultSortOrder();

    public static List<FateSortOrder> DefaultSortOrder()
    {
        return
        [
            new() { Criteria = FateSortCriteria.HasBonusWithTwist, Descending = true },
            new() { Criteria = FateSortCriteria.Progress, Descending = true },
            new() { Criteria = FateSortCriteria.HasBonus, Descending = true },
            new() { Criteria = FateSortCriteria.TimeRemainingUrgent, Descending = true },
            new() { Criteria = FateSortCriteria.TimeRemaining, Descending = false },
            new() { Criteria = FateSortCriteria.Distance, Descending = false },
        ];
    }

    public static FateToolkitSettings Load(JObject source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var settings = new FateToolkitSettings
        {
            MaxDuration = ReadInt(source, nameof(MaxDuration)) ?? 900,
            MinTimeRemaining = ReadInt(source, nameof(MinTimeRemaining)) ?? 120,
            MaxProgress = ReadInt(source, nameof(MaxProgress)) ?? 90,
            MinLevel = ReadInt(source, nameof(MinLevel)) ?? 1,
            MaxLevel = ReadInt(source, nameof(MaxLevel)) ?? 100,
            DisplayNameFormat = ReadString(source, nameof(DisplayNameFormat)) ?? DefaultDisplayNameFormat,
            SwapZones = ReadBool(source, nameof(SwapZones), true),
            BarColour = ReadVector4(source, nameof(BarColour)) ?? new Vector4(0.404f, 0.259f, 0.541f, 1f),
            SpendGemstones = ReadBool(source, nameof(SpendGemstones), false),
            SelectedModeId = ReadString(source, nameof(SelectedModeId)) ?? FateGrindModes.NoneDisplayName,
            BossModPreset = ReadString(source, nameof(BossModPreset)) ?? string.Empty,
            UseClibEngine = ReadBool(source, nameof(UseClibEngine), false),
            EnableBossModAi = ReadBool(source, nameof(EnableBossModAi), true),
        };

        if (source[nameof(Blacklist)] is JObject blacklist)
        {
            foreach (var (type, ids) in blacklist)
            {
                if (ids is not JArray array)
                    continue;

                var set = new HashSet<uint>();
                foreach (var token in array)
                {
                    if (token.Type == JTokenType.Integer)
                        set.Add(token.Value<uint>());
                }

                if (set.Count > 0)
                    settings.Blacklist[type] = set;
            }
        }

        if (source[nameof(BlacklistedRules)] is JArray rules)
        {
            foreach (var token in rules)
            {
                if (token.Type == JTokenType.String && token.Value<string>() is { } rule)
                    settings.BlacklistedRules.Add(rule);
            }
        }

        if (source[nameof(SortOrder)] is JArray sortOrder)
        {
            settings.SortOrder.Clear();
            foreach (var token in sortOrder)
            {
                if (token is not JObject entry)
                    continue;

                var criteria = ReadInt(entry, nameof(FateSortOrder.Criteria));
                if (criteria is null || !Enum.IsDefined(typeof(FateSortCriteria), criteria.Value))
                    continue;

                settings.SortOrder.Add(new FateSortOrder
                {
                    Criteria = (FateSortCriteria)criteria.Value,
                    Descending = ReadBool(entry, nameof(FateSortOrder.Descending), false),
                });
            }
        }

        settings.Normalize();
        return settings;
    }

    public void SaveTo(JObject target)
    {
        ArgumentNullException.ThrowIfNull(target);

        Normalize();
        target[nameof(MaxDuration)] = MaxDuration;
        target[nameof(MinTimeRemaining)] = MinTimeRemaining;
        target[nameof(MaxProgress)] = MaxProgress;
        target[nameof(MinLevel)] = MinLevel;
        target[nameof(MaxLevel)] = MaxLevel;
        target[nameof(DisplayNameFormat)] = DisplayNameFormat;
        target[nameof(SwapZones)] = SwapZones;
        target[nameof(BarColour)] = new JObject
        {
            ["X"] = BarColour.X,
            ["Y"] = BarColour.Y,
            ["Z"] = BarColour.Z,
            ["W"] = BarColour.W,
        };
        target[nameof(SpendGemstones)] = SpendGemstones;
        target[nameof(SelectedModeId)] = SelectedModeId;
        target[nameof(BossModPreset)] = BossModPreset;
        target[nameof(UseClibEngine)] = UseClibEngine;
        target[nameof(EnableBossModAi)] = EnableBossModAi;

        var blacklist = new JObject();
        foreach (var (type, ids) in Blacklist.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            blacklist[type] = new JArray(ids.Order());
        target[nameof(Blacklist)] = blacklist;
        target[nameof(BlacklistedRules)] = new JArray(BlacklistedRules.Order(StringComparer.Ordinal));

        var sortOrder = new JArray();
        foreach (var entry in SortOrder)
        {
            sortOrder.Add(new JObject
            {
                [nameof(FateSortOrder.Criteria)] = (int)entry.Criteria,
                [nameof(FateSortOrder.Descending)] = entry.Descending,
            });
        }

        target[nameof(SortOrder)] = sortOrder;
    }

    public void Normalize()
    {
        MaxDuration = Math.Clamp(MaxDuration, 0, 3600);
        MinTimeRemaining = Math.Clamp(MinTimeRemaining, 0, 3600);
        MaxProgress = Math.Clamp(MaxProgress, 1, 100);
        MinLevel = Math.Clamp(MinLevel, 1, 100);
        MaxLevel = Math.Clamp(MaxLevel, MinLevel, 100);

        if (string.IsNullOrWhiteSpace(DisplayNameFormat))
            DisplayNameFormat = DefaultDisplayNameFormat;

        BarColour = new Vector4(
            Math.Clamp(BarColour.X, 0f, 1f),
            Math.Clamp(BarColour.Y, 0f, 1f),
            Math.Clamp(BarColour.Z, 0f, 1f),
            Math.Clamp(BarColour.W, 0f, 1f));

        if (SortOrder.Count == 0)
            SortOrder = DefaultSortOrder();

        foreach (var key in Blacklist.Where(entry => entry.Value.Count == 0).Select(entry => entry.Key).ToList())
            Blacklist.Remove(key);
    }

    private static int? ReadInt(JObject source, string name)
        => source[name]?.Type == JTokenType.Integer ? source.Value<int>(name) : null;

    private static bool ReadBool(JObject source, string name, bool fallback)
        => source[name]?.Type == JTokenType.Boolean ? source.Value<bool>(name) : fallback;

    private static string? ReadString(JObject source, string name)
        => source[name]?.Type == JTokenType.String ? source.Value<string>(name) : null;

    private static Vector4? ReadVector4(JObject source, string name)
    {
        if (source[name] is not JObject value)
            return null;

        float Read(string key, float fallback)
            => value[key]?.Type is JTokenType.Float or JTokenType.Integer ? value.Value<float>(key) : fallback;

        return new Vector4(Read("X", 0.404f), Read("Y", 0.259f), Read("Z", 0.541f), Read("W", 1f));
    }

    public override string ToString()
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{nameof(FateToolkitSettings)} [{MinLevel}-{MaxLevel}, {SelectedModeId}]");
}

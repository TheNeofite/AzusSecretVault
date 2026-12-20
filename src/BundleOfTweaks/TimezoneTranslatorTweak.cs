using AzusSecretVault.Core;
using Dalamud.Game;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// Translates system message timestamps in chat to the local time zone. Port of the upstream
/// Timezone Translator tweak. The upstream hover tooltip with the original timestamp and the
/// TimeZoneNames package are intentionally omitted; the local zone label is derived from the
/// current UTC offset instead.
/// </summary>
internal sealed class TimezoneTranslatorTweak : BundleTweak
{
    public const string FeatureId = "TimezoneTranslator";

    // The server times are relative to the server associated with a given language,
    // not whatever language the player logs in with.
    private static readonly Dictionary<ClientLanguage, (string Culture, string TimeZone)> Servers = new()
    {
        { ClientLanguage.Japanese, ("ja-JP", "Asia/Tokyo") },
        { ClientLanguage.English, ("en-US", "America/Los_Angeles") },
        { ClientLanguage.German, ("de-DE", "Europe/Berlin") },
        { ClientLanguage.French, ("fr-FR", "Europe/Paris") },
    };

    private readonly Dictionary<ClientLanguage, ServerTimestampTranslator> _translators = [];

    public TimezoneTranslatorTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Timezone Translator";

    public override string Description => "Translates system message timestamps in chat to your time zone.";

    protected override void OnEnable() => OnChatMessage(OnChatMessageReceived);

    protected override void OnDisable() => _translators.Clear();

    private ServerTimestampTranslator? GetTranslator(ClientLanguage language)
    {
        if (_translators.TryGetValue(language, out var translator))
            return translator;

        if (!Servers.TryGetValue(language, out var server))
            return null;

        try
        {
            return _translators[language] = new ServerTimestampTranslator(
                language,
                new CultureInfo(server.Culture),
                TimeZoneInfo.FindSystemTimeZoneById(server.TimeZone));
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            Context.PluginLog.Warning($"{Id}: the server time zone '{server.TimeZone}' is unavailable: {ex.Message}");
            return null;
        }
    }

    private void OnChatMessageReceived(IHandleableChatMessage message)
    {
        if (message.LogKind is not XivChatType.Notice)
            return;
        if (message.Message.TextValue.Length == 0)
            return;

        var language = Plugin.ClientState.ClientLanguage;
        if (GetTranslator(language) is not { } translator)
            return;

        var payloads = message.Message.Payloads;
        var ranges = new (int Start, int End)?[payloads.Count];
        var full = new StringBuilder();
        for (var i = 0; i < payloads.Count; i++)
        {
            if (payloads[i] is TextPayload { Text: { } text })
            {
                ranges[i] = (full.Length, full.Length + text.Length);
                full.Append(text);
            }
        }

        var original = full.ToString();
        var replacements = translator.FindReplacements(original, DateTime.UtcNow, TimeZoneInfo.Local);
        if (replacements.Count == 0)
        {
            if (translator.TimeZoneLabel.IsMatch(original))
            {
                Context.PluginLog.Debug(
                    $"{Id}: notice mentions the server time zone but no timestamp was recognised: [{original}]");
            }

            return;
        }

        var localTz = LocalTzAbbreviation;
        if (!translator.TimeZoneLabel.IsMatch(original)) // jp notices don't state a zone
            replacements[^1] = replacements[^1] with { Text = $"{replacements[^1].Text} ({localTz})" };

        var builder = new SeStringBuilder();
        for (var i = 0; i < payloads.Count; i++)
        {
            if (ranges[i] is not { } range)
            {
                builder.Add(payloads[i]);
                continue;
            }

            foreach (var (text, _) in ServerTimestampTranslator.Split(original, replacements, range.Start, range.End))
                builder.AddText(translator.TimeZoneLabel.Replace(text, _ => localTz));
        }

        message.Message = builder.Build();
        Context.PluginLog.Debug($"{Id}: translated notice [{original}] -> [{message.Message.TextValue}]");
    }

    private static string LocalTzAbbreviation
    {
        get
        {
            var local = TimeZoneInfo.Local;
            var now = DateTime.Now;
            var offset = local.GetUtcOffset(now);
            var sign = offset >= TimeSpan.Zero ? "+" : "-";
            var hours = Math.Abs(offset.Hours).ToString("00", CultureInfo.InvariantCulture);
            var minutes = Math.Abs(offset.Minutes).ToString("00", CultureInfo.InvariantCulture);

            return minutes == "00" ? $"GMT{sign}{hours}" : $"GMT{sign}{hours}:{minutes}";
        }
    }
}

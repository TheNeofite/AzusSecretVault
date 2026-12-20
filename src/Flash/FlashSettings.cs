using Glamourer.Api.Enums;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.Flash;

/// <summary>Which gear the character ends up wearing while a mapped trigger is active.</summary>
internal enum FlashStripMode
{
    /// <summary>Every slot set to "nothing" - fully bare.</summary>
    Smallclothes,

    /// <summary>Every slot set to the corresponding Emperor's New Set piece.</summary>
    EmperorsSet,
}

/// <summary>What kind of game event triggers a mapping.</summary>
internal enum FlashTriggerType
{
    /// <summary>An emote (via the emote wheel, /emote, or a macro).</summary>
    Emote,

    /// <summary>Using a combat/other action.</summary>
    Action,
}

/// <summary>One trigger to gear mapping.</summary>
internal sealed class FlashEntry
{
    public FlashTriggerType TriggerType { get; set; } = FlashTriggerType.Emote;

    public uint EmoteId { get; set; }

    public string EmoteName { get; set; } = string.Empty;

    public uint ActionId { get; set; }

    public string ActionName { get; set; } = string.Empty;

    public float TriggerDelaySeconds { get; set; }

    public bool UseDuration { get; set; }

    public float DurationSeconds { get; set; } = 5f;

    public bool LocalPlayerOnly { get; set; } = true;

    public bool Enabled { get; set; } = true;

    public static FlashEntry FromJson(JObject source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var entry = new FlashEntry
        {
            TriggerType = ReadEnum(source, nameof(TriggerType), FlashTriggerType.Emote),
            EmoteId = ReadUInt(source, nameof(EmoteId)),
            EmoteName = ReadString(source, nameof(EmoteName)),
            ActionId = ReadUInt(source, nameof(ActionId)),
            ActionName = ReadString(source, nameof(ActionName)),
            TriggerDelaySeconds = ReadFloat(source, nameof(TriggerDelaySeconds)),
            UseDuration = ReadBool(source, nameof(UseDuration)),
            DurationSeconds = ReadFloat(source, nameof(DurationSeconds), 5f),
            LocalPlayerOnly = ReadBool(source, nameof(LocalPlayerOnly), true),
            Enabled = ReadBool(source, nameof(Enabled), true),
        };

        entry.Normalize();
        return entry;
    }

    public JObject ToJson()
    {
        Normalize();
        return new JObject
        {
            [nameof(TriggerType)] = TriggerType.ToString(),
            [nameof(EmoteId)] = EmoteId,
            [nameof(EmoteName)] = EmoteName,
            [nameof(ActionId)] = ActionId,
            [nameof(ActionName)] = ActionName,
            [nameof(TriggerDelaySeconds)] = TriggerDelaySeconds,
            [nameof(UseDuration)] = UseDuration,
            [nameof(DurationSeconds)] = DurationSeconds,
            [nameof(LocalPlayerOnly)] = LocalPlayerOnly,
            [nameof(Enabled)] = Enabled,
        };
    }

    public void Normalize()
    {
        EmoteName = (EmoteName ?? string.Empty).Trim();
        ActionName = (ActionName ?? string.Empty).Trim();

        if (!float.IsFinite(TriggerDelaySeconds))
            TriggerDelaySeconds = 0f;
        TriggerDelaySeconds = Math.Clamp(TriggerDelaySeconds, 0f, 60f);

        if (!float.IsFinite(DurationSeconds))
            DurationSeconds = 5f;
        DurationSeconds = Math.Clamp(DurationSeconds, 0f, 300f);
    }

    public string TriggerLabel => TriggerType == FlashTriggerType.Emote
        ? $"[Emote] {EmoteName} ({EmoteId})"
        : $"[Action] {ActionName} ({ActionId})";

    private static bool ReadBool(JObject source, string key, bool fallback = false)
        => source[key]?.Type == JTokenType.Boolean ? source.Value<bool>(key) : fallback;

    private static uint ReadUInt(JObject source, string key)
    {
        if (source[key]?.Type != JTokenType.Integer)
            return 0;

        try
        {
            return source.Value<uint>(key);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return 0;
        }
    }

    private static float ReadFloat(JObject source, string key, float fallback = 0f)
    {
        if (source[key]?.Type is not (JTokenType.Float or JTokenType.Integer))
            return fallback;

        try
        {
            return source.Value<float>(key);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return fallback;
        }
    }

    private static string ReadString(JObject source, string key)
        => source[key]?.Type == JTokenType.String ? source.Value<string>(key) ?? string.Empty : string.Empty;

    private static TEnum ReadEnum<TEnum>(JObject source, string key, TEnum fallback)
        where TEnum : struct, Enum
    {
        var token = source[key];
        if (token is null)
            return fallback;

        if (token.Type == JTokenType.Integer)
            return Enum.IsDefined(typeof(TEnum), token.Value<int>())
                ? (TEnum)Enum.ToObject(typeof(TEnum), token.Value<int>())
                : fallback;

        return token.Type == JTokenType.String
               && Enum.TryParse<TEnum>(token.Value<string>(), ignoreCase: true, out var parsed)
               && Enum.IsDefined(parsed)
            ? parsed
            : fallback;
    }
}

/// <summary>The Flash options stored in this module's isolated settings object.</summary>
internal sealed class FlashSettings
{
    /// <summary>
    /// The equipment slots Flash changes and restores. Weapons are deliberately excluded.
    /// </summary>
    public static readonly IReadOnlyList<ApiEquipSlot> StrippableSlots =
    [
        ApiEquipSlot.Head,
        ApiEquipSlot.Body,
        ApiEquipSlot.Hands,
        ApiEquipSlot.Legs,
        ApiEquipSlot.Feet,
        ApiEquipSlot.Ears,
        ApiEquipSlot.Neck,
        ApiEquipSlot.Wrists,
        ApiEquipSlot.RFinger,
        ApiEquipSlot.LFinger,
    ];

    /// <summary>User-facing names for each strippable slot.</summary>
    public static readonly IReadOnlyDictionary<ApiEquipSlot, string> SlotDisplayNames =
        new Dictionary<ApiEquipSlot, string>
        {
            [ApiEquipSlot.Head] = "Head",
            [ApiEquipSlot.Body] = "Body",
            [ApiEquipSlot.Hands] = "Hands",
            [ApiEquipSlot.Legs] = "Legs",
            [ApiEquipSlot.Feet] = "Feet",
            [ApiEquipSlot.Ears] = "Earrings",
            [ApiEquipSlot.Neck] = "Necklace",
            [ApiEquipSlot.Wrists] = "Bracelet",
            [ApiEquipSlot.RFinger] = "Right Ring",
            [ApiEquipSlot.LFinger] = "Left Ring",
        };

    public List<FlashEntry> Entries { get; set; } = [];

    public bool PluginEnabled { get; set; } = true;

    public FlashStripMode StripMode { get; set; } = FlashStripMode.Smallclothes;

    public HashSet<ApiEquipSlot> EnabledSlots { get; set; } = [.. StrippableSlots];

    public static FlashSettings Load(JObject source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var settings = new FlashSettings
        {
            PluginEnabled = source[nameof(PluginEnabled)]?.Type == JTokenType.Boolean
                ? source.Value<bool>(nameof(PluginEnabled))
                : true,
            StripMode = ReadStripMode(source),
        };

        if (source[nameof(Entries)] is JArray entries)
        {
            foreach (var token in entries)
            {
                if (token is JObject entry)
                    settings.Entries.Add(FlashEntry.FromJson(entry));
            }
        }

        if (source[nameof(EnabledSlots)] is JArray slots)
        {
            var enabled = new HashSet<ApiEquipSlot>();
            foreach (var token in slots)
            {
                if (TryReadSlot(token, out var slot))
                    enabled.Add(slot);
            }

            settings.EnabledSlots = enabled;
        }

        settings.Normalize();
        return settings;
    }

    public void SaveTo(JObject target)
    {
        ArgumentNullException.ThrowIfNull(target);

        Normalize();

        var entries = new JArray();
        foreach (var entry in Entries)
            entries.Add(entry.ToJson());
        target[nameof(Entries)] = entries;
        target[nameof(PluginEnabled)] = PluginEnabled;
        target[nameof(StripMode)] = StripMode.ToString();

        var slots = new JArray();
        foreach (var slot in StrippableSlots)
        {
            if (EnabledSlots.Contains(slot))
                slots.Add((int)slot);
        }

        target[nameof(EnabledSlots)] = slots;
    }

    public void Normalize()
    {
        Entries ??= [];
        for (var i = Entries.Count - 1; i >= 0; i--)
        {
            if (Entries[i] is null)
                Entries.RemoveAt(i);
            else
                Entries[i].Normalize();
        }

        if (!Enum.IsDefined(StripMode))
            StripMode = FlashStripMode.Smallclothes;

        EnabledSlots ??= [.. StrippableSlots];
        EnabledSlots.IntersectWith(StrippableSlots);
    }

    private static FlashStripMode ReadStripMode(JObject source)
    {
        var token = source[nameof(StripMode)];
        if (token is null)
            return FlashStripMode.Smallclothes;

        if (token.Type == JTokenType.Integer)
            return Enum.IsDefined(typeof(FlashStripMode), token.Value<int>())
                ? (FlashStripMode)token.Value<int>()
                : FlashStripMode.Smallclothes;

        return token.Type == JTokenType.String
               && Enum.TryParse<FlashStripMode>(token.Value<string>(), ignoreCase: true, out var parsed)
               && Enum.IsDefined(parsed)
            ? parsed
            : FlashStripMode.Smallclothes;
    }

    private static bool TryReadSlot(JToken token, out ApiEquipSlot slot)
    {
        slot = default;

        if (token.Type == JTokenType.Integer)
        {
            var value = token.Value<int>();
            if (value is < byte.MinValue or > byte.MaxValue)
                return false;

            var parsedValue = (ApiEquipSlot)(byte)value;
            if (!Enum.IsDefined(parsedValue))
                return false;

            slot = parsedValue;
            return StrippableSlots.Contains(slot);
        }

        if (token.Type == JTokenType.String
            && Enum.TryParse<ApiEquipSlot>(token.Value<string>(), ignoreCase: true, out var parsed)
            && StrippableSlots.Contains(parsed))
        {
            slot = parsed;
            return true;
        }

        return false;
    }
}

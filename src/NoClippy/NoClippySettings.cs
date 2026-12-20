using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.NoClippy;

/// <summary>The NoClippy options stored in this module's isolated settings object.</summary>
internal sealed class NoClippySettings
{
    public bool EnableAnimLockComp { get; set; } = true;

    public bool EnableDryRun { get; set; }

    public bool EnableLogging { get; set; }

    public bool EnableEncounterStats { get; set; }

    public bool EnableEncounterStatsLogging { get; set; }

    public Dictionary<uint, float> AnimationLocks { get; set; } = [];

    public ulong TotalActionsReduced { get; set; }

    public double TotalAnimationLockReduction { get; set; }

    public static NoClippySettings Load(JObject source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var settings = new NoClippySettings
        {
            EnableAnimLockComp = ReadBool(source, nameof(EnableAnimLockComp), true),
            EnableDryRun = ReadBool(source, nameof(EnableDryRun), false),
            EnableLogging = ReadBool(source, nameof(EnableLogging), false),
            EnableEncounterStats = ReadBool(source, nameof(EnableEncounterStats), false),
            EnableEncounterStatsLogging = ReadBool(source, nameof(EnableEncounterStatsLogging), false),
            TotalActionsReduced = ReadUnsignedLong(source, nameof(TotalActionsReduced)),
            TotalAnimationLockReduction = ReadDouble(source, nameof(TotalAnimationLockReduction)),
        };

        if (source[nameof(AnimationLocks)] is JObject locks)
        {
            foreach (var property in locks.Properties())
            {
                if (!uint.TryParse(property.Name, out var actionId))
                    continue;
                if (property.Value.Type is not (JTokenType.Float or JTokenType.Integer))
                    continue;

                settings.AnimationLocks[actionId] = property.Value.Value<float>();
            }
        }

        settings.Normalize();
        return settings;
    }

    public void SaveTo(JObject target)
    {
        ArgumentNullException.ThrowIfNull(target);

        Normalize();
        target[nameof(EnableAnimLockComp)] = EnableAnimLockComp;
        target[nameof(EnableDryRun)] = EnableDryRun;
        target[nameof(EnableLogging)] = EnableLogging;
        target[nameof(EnableEncounterStats)] = EnableEncounterStats;
        target[nameof(EnableEncounterStatsLogging)] = EnableEncounterStatsLogging;
        target[nameof(TotalActionsReduced)] = TotalActionsReduced;
        target[nameof(TotalAnimationLockReduction)] = TotalAnimationLockReduction;

        var locks = new JObject();
        foreach (var (actionId, animationLock) in AnimationLocks)
            locks[actionId.ToString(System.Globalization.CultureInfo.InvariantCulture)] = animationLock;
        target[nameof(AnimationLocks)] = locks;
    }

    public void Normalize()
    {
        AnimationLocks ??= [];
        foreach (var actionId in AnimationLocks.Keys.ToArray())
        {
            var value = AnimationLocks[actionId];
            if (!float.IsFinite(value) || value < 0f || value > 60f)
                AnimationLocks.Remove(actionId);
        }

        if (!double.IsFinite(TotalAnimationLockReduction) || TotalAnimationLockReduction < 0)
            TotalAnimationLockReduction = 0;
    }

    public void ResetStatistics()
    {
        TotalActionsReduced = 0;
        TotalAnimationLockReduction = 0;
    }

    private static bool ReadBool(JObject source, string key, bool fallback)
        => source[key]?.Type == JTokenType.Boolean ? source.Value<bool>(key) : fallback;

    private static ulong ReadUnsignedLong(JObject source, string key)
    {
        if (source[key]?.Type != JTokenType.Integer)
            return 0;

        try
        {
            return source.Value<ulong>(key);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return 0;
        }
    }

    private static double ReadDouble(JObject source, string key)
    {
        if (source[key]?.Type is not (JTokenType.Float or JTokenType.Integer))
            return 0;

        try
        {
            return source.Value<double>(key);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return 0;
        }
    }
}

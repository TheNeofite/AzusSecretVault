using AzusSecretVault.BundleOfTweaks;
using AzusSecretVault.Core;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AzusSecretVault.FateToolkit;

/// <summary>
/// Imports the original Fate Tool Kit configuration from <c>ezAutomaton.yaml</c> exactly once.
/// Only the flat values and the simple list structures of the upstream file are read; unknown
/// or newly added upstream fields keep their defaults.
/// </summary>
internal static class FateToolkitSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;
    private const string UpstreamSection = "FateToolKit";

    public static void ImportOnce(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return;

        var config = CbtConfigFile.TryLoad(context, out _);
        if (config is null)
            return;

        var section = config.GetSection(UpstreamSection);
        if (section.Count == 0)
            return;

        var scalars = config.GetScalars(UpstreamSection);
        var target = context.Settings;

        if (scalars.TryGetValue("MaxDuration", out var maxDuration))
            target[nameof(FateToolkitSettings.MaxDuration)] = CbtConfigFile.ParseInt(maxDuration, 900);
        if (scalars.TryGetValue("MinTimeRemaining", out var minTime))
            target[nameof(FateToolkitSettings.MinTimeRemaining)] = CbtConfigFile.ParseInt(minTime, 120);
        if (scalars.TryGetValue("MaxProgress", out var maxProgress))
            target[nameof(FateToolkitSettings.MaxProgress)] = CbtConfigFile.ParseInt(maxProgress, 90);
        if (scalars.TryGetValue("MinLevel", out var minLevel))
            target[nameof(FateToolkitSettings.MinLevel)] = CbtConfigFile.ParseInt(minLevel, 1);
        if (scalars.TryGetValue("MaxLevel", out var maxLevel))
            target[nameof(FateToolkitSettings.MaxLevel)] = CbtConfigFile.ParseInt(maxLevel, 100);
        if (scalars.TryGetValue("DisplayNameFormat", out var displayFormat))
            target[nameof(FateToolkitSettings.DisplayNameFormat)] = Unquote(displayFormat);
        if (scalars.TryGetValue("SwapZones", out var swapZones))
            target[nameof(FateToolkitSettings.SwapZones)] = CbtConfigFile.ParseBool(swapZones, true);
        if (scalars.TryGetValue("SpendGemstones", out var spendGemstones))
            target[nameof(FateToolkitSettings.SpendGemstones)] = CbtConfigFile.ParseBool(spendGemstones, false);

        if (ReadColour(section) is { } colour)
            target[nameof(FateToolkitSettings.BarColour)] = colour;

        var sortOrder = ReadSortOrder(section);
        if (sortOrder.Count > 0)
            target[nameof(FateToolkitSettings.SortOrder)] = sortOrder;

        var blacklist = ReadBlacklist(section);
        if (blacklist.Count > 0)
            target[nameof(FateToolkitSettings.Blacklist)] = blacklist;

        var rules = ReadRuleList(section, "BlacklistedRules");
        if (rules.Count > 0)
            target[nameof(FateToolkitSettings.BlacklistedRules)] = new JArray(rules);

        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
            context.Configuration.SettingsMigrationVersion = 0;
    }

    private static JObject? ReadColour(IReadOnlyList<string> section)
    {
        var inColour = false;
        var values = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var line in section)
        {
            var trimmed = line.Trim();
            if (!inColour)
            {
                if (trimmed.StartsWith("BarColour:", StringComparison.Ordinal))
                    inColour = true;
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith('&'))
                continue;

            var separator = trimmed.IndexOf(": ", StringComparison.Ordinal);
            if (separator <= 0)
            {
                if (!trimmed.StartsWith("X:", StringComparison.Ordinal) && !trimmed.StartsWith("Y:", StringComparison.Ordinal)
                    && !trimmed.StartsWith("Z:", StringComparison.Ordinal) && !trimmed.StartsWith("W:", StringComparison.Ordinal))
                {
                    break;
                }

                continue;
            }

            var key = trimmed[..separator];
            if (key is not ("X" or "Y" or "Z" or "W"))
                break;

            if (float.TryParse(trimmed[(separator + 2)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                values.TryAdd(key, value);
        }

        if (values.Count == 0)
            return null;

        return new JObject
        {
            ["X"] = values.GetValueOrDefault("X", 0.404f),
            ["Y"] = values.GetValueOrDefault("Y", 0.259f),
            ["Z"] = values.GetValueOrDefault("Z", 0.541f),
            ["W"] = values.GetValueOrDefault("W", 1f),
        };
    }

    private static JArray ReadSortOrder(IReadOnlyList<string> section)
    {
        var result = new JArray();
        FateSortOrder? current = null;
        var inSortOrder = false;

        void Flush()
        {
            if (current is null)
                return;
            result.Add(new JObject
            {
                [nameof(FateSortOrder.Criteria)] = (int)current.Criteria,
                [nameof(FateSortOrder.Descending)] = current.Descending,
            });
            current = null;
        }

        foreach (var line in section)
        {
            var trimmed = line.Trim();
            if (!inSortOrder)
            {
                if (trimmed.StartsWith("SortOrder:", StringComparison.Ordinal))
                    inSortOrder = true;
                continue;
            }

            if (trimmed.Length == 0 || trimmed.StartsWith('&'))
                continue;

            if (trimmed.StartsWith("- Criteria: ", StringComparison.Ordinal))
            {
                Flush();
                if (Enum.TryParse<FateSortCriteria>(trimmed[12..].Trim(), ignoreCase: true, out var criteria))
                    current = new FateSortOrder { Criteria = criteria };
                continue;
            }

            if (trimmed.StartsWith("Descending: ", StringComparison.Ordinal) && current is not null)
            {
                current.Descending = CbtConfigFile.ParseBool(trimmed[12..].Trim(), false);
                continue;
            }

            // Anything else ends the first SortOrder block (the upstream file repeats it).
            Flush();
            break;
        }

        Flush();
        return result;
    }

    private static JObject ReadBlacklist(IReadOnlyList<string> section)
    {
        var result = new JObject();
        var inBlacklist = false;
        string? currentType = null;
        JArray? currentIds = null;

        foreach (var line in section)
        {
            var trimmed = line.Trim();
            if (!inBlacklist)
            {
                if (trimmed.StartsWith("Blacklist:", StringComparison.Ordinal))
                    inBlacklist = true;
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) && currentIds is not null)
            {
                if (uint.TryParse(trimmed[2..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                    currentIds.Add(id);
                continue;
            }

            if (trimmed.EndsWith(':') && !trimmed.StartsWith('-'))
            {
                var type = trimmed[..^1].Trim();
                if (type is "Blacklist" or "&o" || type.StartsWith('&'))
                    continue;

                currentType = type;
                currentIds = [];
                result[currentType] = currentIds;
                continue;
            }

            if (currentType is not null && !trimmed.StartsWith('-'))
                break;
        }

        return result;
    }

    private static List<string> ReadRuleList(IReadOnlyList<string> section, string key)
    {
        var result = new List<string>();
        var inList = false;
        foreach (var line in section)
        {
            var trimmed = line.Trim();
            if (!inList)
            {
                if (trimmed.StartsWith(key + ":", StringComparison.Ordinal))
                    inList = true;
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                result.Add(trimmed[2..].Trim());
                continue;
            }

            if (trimmed.Length == 0 || trimmed.StartsWith('&'))
                continue;

            break;
        }

        return result;
    }

    private static string Unquote(string value)
        => value.Length >= 2 && value[0] == '\'' && value[^1] == '\''
            ? value[1..^1]
            : value.Length >= 2 && value[0] == '"' && value[^1] == '"'
                ? value[1..^1]
                : value;
}

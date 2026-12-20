using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;

namespace AzusSecretVault.VanillaPlus;

/// <summary>Imports the enabled modifications of VanillaPlus exactly once.</summary>
internal static class VanillaPlusSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;

    // The feature id in system.config.json differs from the configuration file name for
    // the system configuration search bar.
    private static readonly IReadOnlyDictionary<string, string> ConfigFileNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SystemConfigSearchBar"] = "ConfigSearchBar",
            ["HideUnwantedBanners"] = "HideUnwantedBanners",
            ["LockChatButton"] = "LockChatButton",
        };

    /// <summary>The modifications this module actually hosts.</summary>
    private static readonly HashSet<string> HostedFeatureIds = new(StringComparer.Ordinal)
    {
        "HideUnwantedBanners",
        "ShowAetherytesOnTop",
        "SystemConfigSearchBar",
        "ShowPlayersOnMap",
        "LockChatButton",
    };

    public static void ImportOnce(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return;

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
            return;

        ImportFromDirectory(context, Path.Combine(configDirectory, "VanillaPlus"));
    }

    internal static void ImportFromDirectory(ModuleContext context, string pluginDirectory)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginDirectory);

        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return;

        var systemPath = Path.Combine(pluginDirectory, "Configs", "system.config.json");
        if (!File.Exists(systemPath))
            return;

        JObject system;
        try
        {
            system = JObject.Parse(File.ReadAllText(systemPath));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            context.PluginLog.Error(ex, "VanillaPlus settings could not be imported.");
            return;
        }

        if (system["EnabledModifications"] is not JArray enabledModifications)
            return;

        var imported = new Dictionary<string, JObject>(StringComparer.Ordinal);
        foreach (var token in enabledModifications)
        {
            var id = token.Type == JTokenType.String ? token.Value<string>() : null;
            if (string.IsNullOrWhiteSpace(id) || !HostedFeatureIds.Contains(id))
                continue;

            imported[id] = new JObject { ["Enabled"] = true };
        }

        foreach (var (id, fileName) in ConfigFileNames)
        {
            if (!imported.TryGetValue(id, out var featureConfig))
                continue;

            var path = Path.Combine(pluginDirectory, "Configs", fileName + ".config.json");
            if (!File.Exists(path))
                continue;

            try
            {
                featureConfig.Merge(
                    JObject.Parse(File.ReadAllText(path)),
                    new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                context.PluginLog.Error(ex, $"The VanillaPlus settings at '{path}' could not be imported.");
            }
        }

        if (imported.Count == 0)
            return;

        if (context.Settings["Features"] is not JObject features)
        {
            features = new JObject();
            context.Settings["Features"] = features;
        }

        foreach (var (id, config) in imported)
        {
            if (features[id] is JObject existing)
            {
                existing.Merge(
                    config,
                    new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
            }
            else
            {
                features[id] = config;
            }
        }

        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
            context.Configuration.SettingsMigrationVersion = 0;
    }
}

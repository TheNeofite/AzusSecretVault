using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;

namespace AzusSecretVault.PandorasBox;

/// <summary>
/// Imports the enabled features and per-feature options of the original Pandora's Box plugin
/// exactly once. The import is retried if the vault settings cannot be saved.
/// </summary>
internal static class PandoraSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;

    /// <summary>The features this module hosts, named exactly like the upstream classes.</summary>
    public static readonly string[] FeatureIds =
    [
        "OpenAllCoffers",
        "AutoSelectTurnin",
        "ExtractAll",
        "ATMSolver",
        "TradeAllCollectibles",
        "RepairAll",
        "EnableYesButtons",
        "AutoTankStance",
        "AutoFairy",
        "AutoOpenChests",
        "FCChestQuickDeposit",
        "AutoSyncFate",
        "FATETargeting",
        "AutoVoteMvp",
        "DisableKnownGlam",
        "QuickLowerQuality",
    ];

    public static string? ImportOnce(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return null;

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
            return null;

        var mainPath = Path.Combine(configDirectory, "PandorasBox.json");
        if (!File.Exists(mainPath))
            return null;

        JObject original;
        try
        {
            original = JObject.Parse(File.ReadAllText(mainPath));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            context.PluginLog.Error(ex, $"The original Pandora's Box settings at '{mainPath}' could not be imported.");
            return $"The original settings at '{mainPath}' could not be read. See the Dalamud log for details.";
        }

        var imported = new Dictionary<string, JObject>(StringComparer.Ordinal);
        foreach (var id in FeatureIds)
            imported[id] = new JObject();

        if (original["EnabledFeatures"] is JArray enabledFeatures)
        {
            foreach (var token in enabledFeatures)
            {
                var id = token.Type == JTokenType.String ? token.Value<string>() : null;
                if (id is not null && imported.TryGetValue(id, out var feature))
                    feature["Enabled"] = true;
            }
        }

        var pluginDirectory = Path.Combine(configDirectory, "PandorasBox");
        foreach (var (id, feature) in imported)
        {
            var path = Path.Combine(pluginDirectory, id + ".json");
            if (!File.Exists(path))
                continue;

            try
            {
                if (JToken.Parse(File.ReadAllText(path)) is JObject options)
                {
                    feature.Merge(
                        options,
                        new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                context.PluginLog.Error(ex, $"The original Pandora's Box settings at '{path}' could not be imported.");
            }
        }

        if (context.Settings["Features"] is not JObject features)
        {
            features = new JObject();
            context.Settings["Features"] = features;
        }

        foreach (var (id, feature) in imported)
        {
            if (features[id] is JObject existing)
            {
                existing.Merge(
                    feature,
                    new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
            }
            else
            {
                features[id] = feature;
            }
        }

        var previousMigrationVersion = context.Configuration.SettingsMigrationVersion;
        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
        {
            context.Configuration.SettingsMigrationVersion = previousMigrationVersion;
            const string error =
                "The imported Pandora's Box settings could not be saved. The import will be retried.";
            context.PluginLog.Error(error);
            return error;
        }

        return null;
    }
}

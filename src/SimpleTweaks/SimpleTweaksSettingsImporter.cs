using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Imports the enabled Simple Tweaks options exactly once.</summary>
internal static class SimpleTweaksSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;

    public const string ImprovedCraftingLogKey = "UiAdjustments@ImprovedCraftingLog";

    // The old Stop Crafting Button tweak was merged into Improved Crafting Log upstream.
    private static readonly Dictionary<string, string> EnabledAliases = new(StringComparer.Ordinal)
    {
        ["UiAdjustments@StopCraftingButton"] = ImprovedCraftingLogKey,
        // Upstream's own key for the tweak (its class has no TweakKey attribute).
        ["ImprovedCraftingLog"] = ImprovedCraftingLogKey,
    };

    public static void ImportOnce(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return;

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
            return;

        ImportFromDirectory(context, configDirectory);
    }

    internal static void ImportFromDirectory(ModuleContext context, string configDirectory)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);

        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return;

        var pluginDirectory = Path.Combine(configDirectory, "SimpleTweaksPlugin");
        var mainConfigPath = Path.Combine(configDirectory, "SimpleTweaksPlugin.json");
        if (!File.Exists(mainConfigPath))
            return;

        JObject mainConfig;
        try
        {
            mainConfig = JObject.Parse(File.ReadAllText(mainConfigPath));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            context.PluginLog.Error(ex, "Simple Tweaks settings could not be imported.");
            return;
        }

        if (mainConfig["EnabledTweaks"] is not JArray enabledTweaks)
            return;

        if (context.Settings["Features"] is not JObject features)
        {
            features = new JObject();
            context.Settings["Features"] = features;
        }

        var imported = false;
        foreach (var token in enabledTweaks)
        {
            var id = token.Type == JTokenType.String ? token.Value<string>() : null;
            if (string.IsNullOrWhiteSpace(id))
                continue;

            imported |= ImportFeature(features, pluginDirectory, context, id, id);
            if (EnabledAliases.TryGetValue(id, out var alias))
                imported |= ImportFeature(features, pluginDirectory, context, alias, id);
        }

        if (!imported)
            return;

        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
            context.Configuration.SettingsMigrationVersion = 0;
    }

    private static bool ImportFeature(
        JObject features,
        string pluginDirectory,
        ModuleContext context,
        string featureId,
        string configFileId)
    {
        if (features[featureId] is not JObject featureConfig)
        {
            featureConfig = new JObject();
            features[featureId] = featureConfig;
        }

        featureConfig["Enabled"] = true;

        // Tweak-specific values live in one file per tweak, named like the tweak id.
        var tweakPath = Path.Combine(pluginDirectory, configFileId + ".json");
        if (!File.Exists(tweakPath))
            return true;

        try
        {
            featureConfig.Merge(
                JObject.Parse(File.ReadAllText(tweakPath)),
                new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            context.PluginLog.Error(ex, $"The Simple Tweaks settings at '{tweakPath}' could not be imported.");
        }

        return true;
    }
}

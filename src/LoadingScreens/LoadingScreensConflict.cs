using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AzusSecretVault.LoadingScreens;

/// <summary>Other loading-screen replacements that own the same native loading-screen surface.</summary>
internal enum LoadingScreenConflict
{
    None,
    CustomLoadingScreens,
    FancyLoadingScreens,
    VanillaPlusFancyLoadingScreens,
}

/// <summary>
/// Detects the original Custom Loading Screens plugin, Fancy Loading Screens and VanillaPlus'
/// FancyLoadingScreens feature, which all attach artwork to the same <c>_LocationTitle</c> add-on.
/// </summary>
internal static class LoadingScreensConflictDetector
{
    private const string CustomLoadingScreensPlugin = "CustomLoadingScreens";
    private const string FancyLoadingScreensPlugin = "Dalamud.LoadingImage";
    private const string VanillaPlusPlugin = "VanillaPlus";
    private const string VanillaPlusFancyLoadingScreensFeature = "FancyLoadingScreens";

    public static LoadingScreenConflict Detect(IEnumerable<string> loadedPluginInternalNames, string? pluginConfigDirectory)
    {
        ArgumentNullException.ThrowIfNull(loadedPluginInternalNames);

        var loaded = new HashSet<string>(
            loadedPluginInternalNames.Where(name => !string.IsNullOrWhiteSpace(name)),
            StringComparer.OrdinalIgnoreCase);

        if (loaded.Contains(CustomLoadingScreensPlugin))
            return LoadingScreenConflict.CustomLoadingScreens;

        if (loaded.Contains(FancyLoadingScreensPlugin))
            return LoadingScreenConflict.FancyLoadingScreens;

        if (loaded.Contains(VanillaPlusPlugin)
            && !string.IsNullOrWhiteSpace(pluginConfigDirectory)
            && IsVanillaPlusFancyLoadingScreensEnabled(pluginConfigDirectory))
        {
            return LoadingScreenConflict.VanillaPlusFancyLoadingScreens;
        }

        return LoadingScreenConflict.None;
    }

    internal static bool IsVanillaPlusFancyLoadingScreensEnabled(string pluginConfigDirectory)
    {
        var configPath = Path.Combine(pluginConfigDirectory, "VanillaPlus", "Configs", "system.config.json");
        try
        {
            if (!File.Exists(configPath))
                return false;

            return IsFeatureEnabledInJson(File.ReadAllText(configPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    internal static bool IsFeatureEnabledInJson(string json)
    {
        try
        {
            var root = JObject.Parse(json);
            return root["EnabledModifications"] is JArray modifications
                && modifications.Any(token =>
                    token.Type == JTokenType.String
                    && string.Equals(token.Value<string>(), VanillaPlusFancyLoadingScreensFeature, StringComparison.Ordinal));
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

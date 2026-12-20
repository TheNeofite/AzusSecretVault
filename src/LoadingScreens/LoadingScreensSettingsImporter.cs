using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;

namespace AzusSecretVault.LoadingScreens;

/// <summary>
/// Imports the image list written by the original Custom Loading Screens plugin exactly once.
/// </summary>
internal static class LoadingScreensSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;

    public static (LoadingScreensSettings Settings, bool Imported, string? Error) LoadOrImport(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            const string error = "The Dalamud plugin-config directory is unavailable.";
            context.PluginLog.Error(new InvalidOperationException(error), error);
            return (LoadingScreensSettings.Load(context.Settings), false, error);
        }

        var originalConfigPath = Path.Combine(configDirectory, "CustomLoadingScreens.json");
        var result = ImportFromFile(context, originalConfigPath);
        if (result.Error is not null)
            context.PluginLog.Error(new InvalidOperationException(result.Error), result.Error);
        return result;
    }

    internal static (LoadingScreensSettings Settings, bool Imported, string? Error) ImportFromFile(
        ModuleContext context,
        string originalConfigPath)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalConfigPath);

        var existing = LoadingScreensSettings.Load(context.Settings);
        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return (existing, false, null);

        // If the original plugin has never run, there is nothing to import yet. The migration
        // remains pending and can be completed on a later module start.
        if (!File.Exists(originalConfigPath))
            return (existing, false, null);

        JObject originalConfiguration;
        try
        {
            originalConfiguration = JObject.Parse(File.ReadAllText(originalConfigPath));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            var error = $"The original Custom Loading Screens settings at '{originalConfigPath}' could not be imported.";
            return (existing, false, error);
        }

        // Only the fields understood by LoadingScreensSettings are copied; original $type and
        // Version metadata stay out of the vault's module settings.
        var imported = LoadingScreensSettings.Load(originalConfiguration);

        // Merge instead of replace: the original config may appear after the user has already
        // built a list in the vault, and that list must not be discarded.
        if (existing.ImagePaths.Count == 0)
        {
            imported.SaveTo(context.Settings);
        }
        else
        {
            foreach (var path in imported.ImagePaths)
            {
                if (!existing.ImagePaths.Exists(candidate
                        => string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase)))
                {
                    existing.ImagePaths.Add(path);
                }
            }

            existing.SaveTo(context.Settings);
        }

        var merged = LoadingScreensSettings.Load(context.Settings);
        var previousMigrationVersion = context.Configuration.SettingsMigrationVersion;
        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
        {
            context.Configuration.SettingsMigrationVersion = previousMigrationVersion;
            const string error = "The imported Custom Loading Screens settings could not be saved. The import will be retried.";
            return (merged, false, error);
        }

        return (merged, true, null);
    }
}

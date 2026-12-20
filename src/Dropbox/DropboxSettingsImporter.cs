using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Linq;

namespace AzusSecretVault.Dropbox;

/// <summary>
/// Imports the configuration written by the original Dropbox plugin exactly once.
/// </summary>
internal static class DropboxSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;

    public static (DropboxSettings Settings, bool Imported, string? Error) LoadOrImport(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            const string error = "The Dalamud plugin-config directory is unavailable.";
            context.PluginLog.Error(new InvalidOperationException(error), error);
            return (DropboxSettings.Load(context.Settings), false, error);
        }

        // Older ECommons versions write pluginConfigs\Dropbox.json; newer ones use a
        // plugin directory with DefaultConfig.json.
        var candidates = new[]
        {
            Path.Combine(configDirectory, "Dropbox", "DefaultConfig.json"),
            Path.Combine(configDirectory, "Dropbox", "Config.json"),
            Path.Combine(configDirectory, "Dropbox.json"),
        };
        var originalConfigPath = candidates.FirstOrDefault(File.Exists);
        if (originalConfigPath is null)
            return (DropboxSettings.Load(context.Settings), false, null);

        var result = ImportFromFile(context, originalConfigPath);
        if (result.Error is not null)
            context.PluginLog.Error(new InvalidOperationException(result.Error), result.Error);
        return result;
    }

    internal static (DropboxSettings Settings, bool Imported, string? Error) ImportFromFile(
        ModuleContext context,
        string originalConfigPath)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalConfigPath);

        var existing = DropboxSettings.Load(context.Settings);
        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return (existing, false, null);

        if (!File.Exists(originalConfigPath))
            return (existing, false, null);

        JObject originalConfiguration;
        try
        {
            originalConfiguration = JObject.Parse(File.ReadAllText(originalConfigPath));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            var error = $"The original Dropbox settings at '{originalConfigPath}' could not be imported.";
            return (existing, false, error);
        }

        var imported = DropboxSettings.Load(originalConfiguration);
        var importedValues = new JObject();
        imported.SaveTo(importedValues);

        // Merge instead of replace: the original config may appear after the user has already
        // configured this module, and their own values must win.
        foreach (var property in importedValues.Properties())
        {
            if (context.Settings[property.Name] is null)
                context.Settings[property.Name] = property.Value.DeepClone();
        }

        var merged = DropboxSettings.Load(context.Settings);
        var previousMigrationVersion = context.Configuration.SettingsMigrationVersion;
        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
        {
            context.Configuration.SettingsMigrationVersion = previousMigrationVersion;
            const string error =
                "The imported Dropbox settings could not be saved. The import will be retried.";
            return (merged, false, error);
        }

        return (merged, true, null);
    }
}

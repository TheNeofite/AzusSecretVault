using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;

namespace AzusSecretVault.Bdth;

/// <summary>
/// Imports the settings written by the original BDTHPlugin exactly once.
/// </summary>
/// <remarks>
/// Dalamud stores the original plugin's configuration as <c>BDTHPlugin.json</c> beside the
/// vault's configuration. The migration marker lives outside the module's settings JObject so
/// imported values stay clean and a completed import is never repeated automatically.
/// </remarks>
internal static class BdthSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;

    public static (BdthSettings Settings, bool Imported, string? Error) LoadOrImport(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            const string error = "The Dalamud plugin-config directory is unavailable.";
            context.PluginLog.Error(new InvalidOperationException(error), error);
            return (BdthSettings.Load(context.Settings), false, error);
        }

        var originalConfigPath = Path.Combine(configDirectory, "BDTHPlugin.json");
        var result = ImportFromFile(context, originalConfigPath);
        if (result.Error is not null)
            context.PluginLog.Error(new InvalidOperationException(result.Error), result.Error);
        return result;
    }

    internal static (BdthSettings Settings, bool Imported, string? Error) ImportFromFile(
        ModuleContext context,
        string originalConfigPath)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalConfigPath);

        var existing = BdthSettings.Load(context.Settings);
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
            var error = $"The original BDTH settings at '{originalConfigPath}' could not be imported.";
            return (existing, false, error);
        }

        // Only the fields understood by BdthSettings are copied; original $type and Version
        // metadata stay out of the vault's module settings.
        var imported = BdthSettings.Load(originalConfiguration);
        var previousMigrationVersion = context.Configuration.SettingsMigrationVersion;

        // Existing vault values win: only keys that were never configured are imported.
        var importedObject = new JObject();
        imported.SaveTo(importedObject);
        foreach (var property in importedObject.Properties())
        {
            if (context.Settings[property.Name] == null)
                context.Settings[property.Name] = property.Value.DeepClone();
        }

        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
        {
            // The on-disk marker was not written. Keep the migration pending so a later module
            // start can retry instead of silently treating an unsaved import as complete.
            context.Configuration.SettingsMigrationVersion = previousMigrationVersion;
            const string error = "The imported original BDTH settings could not be saved. The import will be retried.";
            return (imported, false, error);
        }

        return (BdthSettings.Load(context.Settings), true, null);
    }
}

using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;

namespace AzusSecretVault.Cammy;

/// <summary>
/// Imports the settings written by the original Cammy plugin exactly once.
/// </summary>
/// <remarks>
/// Dalamud stores plugin configurations as JSON files named after the plugin's internal name.
/// The original Cammy plugin therefore uses <c>Cammy.json</c> beside the vault's own
/// <c>AzusSecretVault.json</c> file. The import version is kept outside the upstream-compatible
/// Cammy settings so it can never repeat and overwrite settings that were subsequently changed
/// in the vault.
/// </remarks>
internal static class CammySettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;

    public static (CammySettings Settings, bool Imported, string? Error) LoadOrImport(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var existing = CammySettings.Load(context.Settings);
        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return (existing, false, null);

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            const string error = "The Dalamud plugin-config directory is unavailable.";
            context.PluginLog.Error(new InvalidOperationException(error), error);
            return (existing, false, error);
        }

        var originalConfigPath = Path.Combine(configDirectory, "Cammy.json");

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
            var error = $"The original Cammy settings at '{originalConfigPath}' could not be imported.";
            context.PluginLog.Error(ex, error);
            return (existing, false, error);
        }

        // This is an explicitly requested, one-time migration. Only the fields understood by
        // CammySettings are copied; original $type, PluginVersion and Version metadata stay out
        // of the vault's module settings.
        var imported = CammySettings.Load(originalConfiguration);
        var previousMigrationVersion = context.Configuration.SettingsMigrationVersion;
        imported.SaveTo(context.Settings);
        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
        {
            // The on-disk marker was not written. Keep the migration pending so a later module
            // start can retry instead of silently treating an unsaved import as complete.
            context.Configuration.SettingsMigrationVersion = previousMigrationVersion;
            const string error = "The imported original Cammy settings could not be saved. The import will be retried.";
            context.PluginLog.Error(new InvalidOperationException(error), error);
            return (imported, false, error);
        }

        return (imported, true, null);
    }
}

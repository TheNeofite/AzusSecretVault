using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;

namespace AzusSecretVault.NoClippy;

/// <summary>
/// Imports the settings written by the original NoClippy plugin exactly once.
/// </summary>
/// <remarks>
/// The original configuration uses the same key names as the vault's settings object, so the
/// learned animation-lock table and the lifetime statistics can be read directly. Keys that the
/// vault does not host (chat-log routing, status prediction) are ignored by the settings reader.
/// </remarks>
internal static class NoClippySettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;

    public static (NoClippySettings Settings, bool Imported, string? Error) LoadOrImport(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            const string error = "The Dalamud plugin-config directory is unavailable.";
            context.PluginLog.Error(new InvalidOperationException(error), error);
            return (NoClippySettings.Load(context.Settings), false, error);
        }

        var result = ImportFromFile(context, Path.Combine(configDirectory, "NoClippy.json"));
        if (result.Error is not null)
            context.PluginLog.Error(new InvalidOperationException(result.Error), result.Error);
        return result;
    }

    internal static (NoClippySettings Settings, bool Imported, string? Error) ImportFromFile(
        ModuleContext context,
        string originalConfigPath)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalConfigPath);

        var existing = NoClippySettings.Load(context.Settings);
        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return (existing, false, null);

        // If the original plugin has never run, there is nothing to import yet.
        if (!File.Exists(originalConfigPath))
            return (existing, false, null);

        JObject originalConfiguration;
        try
        {
            originalConfiguration = JObject.Parse(File.ReadAllText(originalConfigPath));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            var error = $"The original NoClippy settings at '{originalConfigPath}' could not be imported.";
            return (existing, false, error);
        }

        var imported = NoClippySettings.Load(originalConfiguration);
        var previousMigrationVersion = context.Configuration.SettingsMigrationVersion;
        imported.SaveTo(context.Settings);
        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
        {
            context.Configuration.SettingsMigrationVersion = previousMigrationVersion;
            const string error = "The imported original NoClippy settings could not be saved. The import will be retried.";
            return (imported, false, error);
        }

        return (imported, true, null);
    }
}

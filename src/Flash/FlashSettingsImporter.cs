using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;

namespace AzusSecretVault.Flash;

/// <summary>Imports the configuration written by the original Flash plugin exactly once.</summary>
internal static class FlashSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 2;

    /// <summary>
    /// The first import carried entries, slots and strip mode. The second one only carries the
    /// master switch, so user changes made after the first import stay untouched.
    /// </summary>
    private const int MasterSwitchMigrationVersion = 1;

    public static (FlashSettings Settings, bool Imported, string? Error) LoadOrImport(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            const string error = "The Dalamud plugin-config directory is unavailable.";
            context.PluginLog.Error(new InvalidOperationException(error), error);
            return (FlashSettings.Load(context.Settings), false, error);
        }

        var originalConfigPath = Path.Combine(configDirectory, "Flash.json");
        if (!File.Exists(originalConfigPath))
            return (FlashSettings.Load(context.Settings), false, null);

        var result = ImportFromFile(context, originalConfigPath);
        if (result.Error is not null)
            context.PluginLog.Error(new InvalidOperationException(result.Error), result.Error);
        return result;
    }

    internal static (FlashSettings Settings, bool Imported, string? Error) ImportFromFile(
        ModuleContext context,
        string originalConfigPath)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalConfigPath);

        var existing = FlashSettings.Load(context.Settings);
        var currentVersion = context.Configuration.SettingsMigrationVersion;
        if (currentVersion >= OriginalSettingsMigrationVersion)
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
            var error = $"The original Flash settings at '{originalConfigPath}' could not be imported.";
            return (existing, false, error);
        }

        var imported = currentVersion >= MasterSwitchMigrationVersion
            ? ImportMasterSwitch(originalConfiguration, existing)
            : FlashSettings.Load(originalConfiguration);
        var previousMigrationVersion = context.Configuration.SettingsMigrationVersion;
        imported.SaveTo(context.Settings);
        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
        {
            context.Configuration.SettingsMigrationVersion = previousMigrationVersion;
            const string error = "The imported Flash settings could not be saved. The import will be retried.";
            return (imported, false, error);
        }

        return (imported, true, null);
    }

    private static FlashSettings ImportMasterSwitch(JObject original, FlashSettings existing)
    {
        if (original[nameof(FlashSettings.PluginEnabled)]?.Type == JTokenType.Boolean)
            existing.PluginEnabled = original.Value<bool>(nameof(FlashSettings.PluginEnabled));
        return existing;
    }
}

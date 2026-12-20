using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;

namespace AzusSecretVault.Physics;

/// <summary>
/// Imports the settings written by the original High FPS Physics plugin exactly once.
/// </summary>
/// <remarks>
/// The original stores its target rate as <c>TargetFPS</c>; the vault stores <c>TargetFps</c>.
/// The migration marker lives outside the module's settings object, so a completed import is
/// never repeated and the stored values stay clean.
/// </remarks>
internal static class PhysicsSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;

    public static (PhysicsSettings Settings, bool Imported, string? Error) LoadOrImport(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            const string error = "The Dalamud plugin-config directory is unavailable.";
            context.PluginLog.Error(new InvalidOperationException(error), error);
            return (PhysicsSettings.Load(context.Settings), false, error);
        }

        var result = ImportFromFile(context, Path.Combine(configDirectory, "HighFpsPhysicsPlugin.json"));
        if (result.Error is not null)
            context.PluginLog.Error(new InvalidOperationException(result.Error), result.Error);
        return result;
    }

    internal static (PhysicsSettings Settings, bool Imported, string? Error) ImportFromFile(
        ModuleContext context,
        string originalConfigPath)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalConfigPath);

        var existing = PhysicsSettings.Load(context.Settings);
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
            var error = $"The original High FPS Physics settings at '{originalConfigPath}' could not be imported.";
            return (existing, false, error);
        }

        var mapped = new JObject();
        if (originalConfiguration[nameof(PhysicsSettings.EnableOnStartup)] is { Type: JTokenType.Boolean } startup)
            mapped[nameof(PhysicsSettings.EnableOnStartup)] = startup;
        if (originalConfiguration["TargetFPS"] is { } target
            && target.Type is JTokenType.Float or JTokenType.Integer)
        {
            mapped[nameof(PhysicsSettings.TargetFps)] = target;
        }

        var imported = PhysicsSettings.Load(mapped);
        var previousMigrationVersion = context.Configuration.SettingsMigrationVersion;
        imported.SaveTo(context.Settings);
        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
        {
            // The on-disk marker was not written. Keep the migration pending so a later module
            // start can retry instead of silently treating an unsaved import as complete.
            context.Configuration.SettingsMigrationVersion = previousMigrationVersion;
            const string error = "The imported original High FPS Physics settings could not be saved. The import will be retried.";
            return (imported, false, error);
        }

        return (imported, true, null);
    }
}

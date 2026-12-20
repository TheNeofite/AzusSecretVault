using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Numerics;

namespace AzusSecretVault.EnhancedContextMenu;

/// <summary>
/// Imports the settings written by the original Enhanced Context Menu plugin exactly once.
/// </summary>
/// <remarks>
/// The original and the vault use different shapes for the same values: the original stores
/// colors as <c>Vector4</c> objects and the panel direction as an enum number, while the vault
/// stores colors as arrays and the direction as its enum name. <see cref="ConvertOriginalConfiguration"/>
/// performs that translation before the vault settings read the result.
/// </remarks>
internal static class EnhancedContextMenuSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;

    private static readonly string[] ColorKeys =
    [
        nameof(EnhancedContextMenuSettings.Background),
        nameof(EnhancedContextMenuSettings.BackgroundActive),
        nameof(EnhancedContextMenuSettings.HeaderText),
        nameof(EnhancedContextMenuSettings.Border),
        nameof(EnhancedContextMenuSettings.Text),
        nameof(EnhancedContextMenuSettings.TextActive),
    ];

    public static (EnhancedContextMenuSettings Settings, bool Imported, string? Error) LoadOrImport(
        ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            const string error = "The Dalamud plugin-config directory is unavailable.";
            context.PluginLog.Error(new InvalidOperationException(error), error);
            return (EnhancedContextMenuSettings.Load(context.Settings), false, error);
        }

        var result = ImportFromFile(context, Path.Combine(configDirectory, "EnhancedContextMenu.json"));
        if (result.Error is not null)
            context.PluginLog.Error(new InvalidOperationException(result.Error), result.Error);
        return result;
    }

    internal static (EnhancedContextMenuSettings Settings, bool Imported, string? Error) ImportFromFile(
        ModuleContext context,
        string originalConfigPath)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalConfigPath);

        var existing = EnhancedContextMenuSettings.Load(context.Settings);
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
            var error = $"The original Enhanced Context Menu settings at '{originalConfigPath}' could not be imported.";
            return (existing, false, error);
        }

        var imported = EnhancedContextMenuSettings.Load(ConvertOriginalConfiguration(originalConfiguration));
        var previousMigrationVersion = context.Configuration.SettingsMigrationVersion;
        imported.SaveTo(context.Settings);
        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
        {
            context.Configuration.SettingsMigrationVersion = previousMigrationVersion;
            const string error = "The imported original Enhanced Context Menu settings could not be saved. The import will be retried.";
            return (imported, false, error);
        }

        return (imported, true, null);
    }

    /// <summary>Translates the original configuration into the vault's settings shape.</summary>
    internal static JObject ConvertOriginalConfiguration(JObject original)
    {
        ArgumentNullException.ThrowIfNull(original);

        var mapped = new JObject();
        if (original["Enabled"] is { Type: JTokenType.Boolean } enabled)
            mapped[nameof(EnhancedContextMenuSettings.Active)] = enabled;

        CopyScalar(original, mapped, nameof(EnhancedContextMenuSettings.ShowHeader));
        CopyScalar(original, mapped, nameof(EnhancedContextMenuSettings.FontSizePx));
        CopyScalar(original, mapped, nameof(EnhancedContextMenuSettings.FontScalePercent));
        CopyScalar(original, mapped, nameof(EnhancedContextMenuSettings.OffsetX));
        CopyScalar(original, mapped, nameof(EnhancedContextMenuSettings.OffsetY));
        CopyScalar(original, mapped, nameof(EnhancedContextMenuSettings.OverridePluginTextColor));

        if (original[nameof(EnhancedContextMenuSettings.Direction)]?.Type == JTokenType.Integer)
        {
            var value = original.Value<int>(nameof(EnhancedContextMenuSettings.Direction));
            if (Enum.IsDefined(typeof(ContextMenuPanelDirection), value))
                mapped[nameof(EnhancedContextMenuSettings.Direction)] =
                    ((ContextMenuPanelDirection)value).ToString();
        }

        foreach (var key in ColorKeys)
        {
            if (TryReadColor(original[key], out var color))
                mapped[key] = new JArray(color.X, color.Y, color.Z, color.W);
        }

        // The original entry records use the same field names as the vault's records.
        if (original[nameof(EnhancedContextMenuSettings.Entries)] is JArray entries)
            mapped[nameof(EnhancedContextMenuSettings.Entries)] = entries.DeepClone();

        return mapped;
    }

    private static void CopyScalar(JObject source, JObject target, string key)
    {
        if (source[key] is { } token)
            target[key] = token.DeepClone();
    }

    private static bool TryReadColor(JToken? token, out Vector4 color)
    {
        color = default;
        if (token is not JObject value)
            return false;

        try
        {
            color = new Vector4(
                value.Value<float>("X"),
                value.Value<float>("Y"),
                value.Value<float>("Z"),
                value.Value<float>("W"));
            return true;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return false;
        }
    }
}

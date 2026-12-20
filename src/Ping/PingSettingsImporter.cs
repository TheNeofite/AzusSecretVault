using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Numerics;

namespace AzusSecretVault.Ping;

/// <summary>
/// Imports the settings written by the original PingPlugin exactly once.
/// </summary>
/// <remarks>
/// The original stores colors and window positions as <c>Vector4</c>/<c>Vector2</c> objects and
/// selects the display through a single <c>DisplayMode</c> enum, while the vault stores arrays
/// and independent display switches. <see cref="ConvertOriginalConfiguration"/> performs that
/// translation. The original font scale is not imported because the vault uses Dalamud's
/// default font atlas.
/// </remarks>
internal static class PingSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;

    public static (PingSettings Settings, bool Imported, string? Error) LoadOrImport(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            const string error = "The Dalamud plugin-config directory is unavailable.";
            context.PluginLog.Error(new InvalidOperationException(error), error);
            return (PingSettings.Load(context.Settings), false, error);
        }

        var result = ImportFromFile(context, Path.Combine(configDirectory, "PingPlugin.json"));
        if (result.Error is not null)
            context.PluginLog.Error(new InvalidOperationException(result.Error), result.Error);
        return result;
    }

    internal static (PingSettings Settings, bool Imported, string? Error) ImportFromFile(
        ModuleContext context,
        string originalConfigPath)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalConfigPath);

        var existing = PingSettings.Load(context.Settings);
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
            var error = $"The original Ping settings at '{originalConfigPath}' could not be imported.";
            return (existing, false, error);
        }

        var imported = PingSettings.Load(ConvertOriginalConfiguration(originalConfiguration));
        var previousMigrationVersion = context.Configuration.SettingsMigrationVersion;
        imported.SaveTo(context.Settings);
        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
        {
            context.Configuration.SettingsMigrationVersion = previousMigrationVersion;
            const string error = "The imported original Ping settings could not be saved. The import will be retried.";
            return (imported, false, error);
        }

        return (imported, true, null);
    }

    /// <summary>Translates the original configuration into the vault's settings shape.</summary>
    internal static JObject ConvertOriginalConfiguration(JObject original)
    {
        ArgumentNullException.ThrowIfNull(original);

        var mapped = new JObject();
        foreach (var key in new[]
        {
            nameof(PingSettings.MonitorIsVisible),
            nameof(PingSettings.GraphIsVisible),
            nameof(PingSettings.ClickThrough),
            nameof(PingSettings.LockWindows),
            nameof(PingSettings.HideErrors),
            nameof(PingSettings.HideOverlaysDuringCutscenes),
            nameof(PingSettings.HideAveragePing),
            nameof(PingSettings.ServerBarDisplayLast),
            nameof(PingSettings.ServerBarDisplayAverage),
        })
        {
            if (original[key] is { Type: JTokenType.Boolean } token)
                mapped[key] = token;
        }

        if (original[nameof(PingSettings.MonitorBgAlpha)]?.Type is JTokenType.Float or JTokenType.Integer)
            mapped[nameof(PingSettings.MonitorBgAlpha)] = original[nameof(PingSettings.MonitorBgAlpha)];
        if (original[nameof(PingSettings.PingQueueSize)]?.Type == JTokenType.Integer)
            mapped[nameof(PingSettings.PingQueueSize)] = original[nameof(PingSettings.PingQueueSize)];

        // DisplayMode: Default, Micro, Minimal, ServerBar. Micro has no exact equivalent and is
        // mapped to the one-line minimal monitor.
        if (original["DisplayMode"]?.Type == JTokenType.Integer)
        {
            switch (original.Value<int>("DisplayMode"))
            {
                case 1:
                    mapped[nameof(PingSettings.MinimalDisplay)] = true;
                    if (original["MicroDisplayAverage"]?.Type == JTokenType.Boolean)
                        mapped[nameof(PingSettings.HideAveragePing)] = !original.Value<bool>("MicroDisplayAverage");
                    if (original["MicroDisplayLast"]?.Type == JTokenType.Boolean)
                        mapped[nameof(PingSettings.HideLastPing)] = !original.Value<bool>("MicroDisplayLast");

                    break;
                case 2:
                    mapped[nameof(PingSettings.MinimalDisplay)] = true;
                    break;
                case 3:
                    mapped[nameof(PingSettings.ShowInServerBar)] = true;
                    break;
            }
        }

        foreach (var (originalKey, portKey) in new[]
        {
            ("MonitorFontColor", nameof(PingSettings.MonitorFontColor)),
            ("MonitorErrorFontColor", nameof(PingSettings.MonitorErrorFontColor)),
        })
        {
            if (TryReadColor(original[originalKey], out var color))
                mapped[portKey] = new JArray(color.X, color.Y, color.Z, color.W);
        }

        foreach (var (originalKey, portKey) in new[]
        {
            ("MonitorPosition", nameof(PingSettings.MonitorPosition)),
            ("GraphPosition", nameof(PingSettings.GraphPosition)),
        })
        {
            if (TryReadVector2(original[originalKey], out var position))
                mapped[portKey] = new JArray(position.X, position.Y);
        }

        return mapped;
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

    private static bool TryReadVector2(JToken? token, out Vector2 position)
    {
        position = default;
        if (token is not JObject value)
            return false;

        try
        {
            position = new Vector2(value.Value<float>("X"), value.Value<float>("Y"));
            return true;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return false;
        }
    }
}

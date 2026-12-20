// Source of this module:
// - Module id: high-fps-physics
// - Feature name: High FPS Physics
// - Plugin: HighFpsPhysicsPlugin
// - Original author: ItsLunaYup
// - Repository: this source tree (privately maintained, no upstream tracking)
// - Reviewed version: 10.0.0.0
// - Reviewed commit: local-snapshot-2026-12-16
// - Upstream files: SamplePlugin/HighFpsPhysicsPlugin.cs, SamplePlugin/Physics.cs, SamplePlugin/Configuration.cs, SamplePlugin/PluginUI.cs
// - Adaptation: Privately maintained Vault module. The physics hook and time-slice logic are instance-owned; settings and controls live in the Vault module card, and the standalone /physics command is replaced by /azu physics.
using AzusSecretVault.Core;
using AzusSecretVault.Physics;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.Modules;

/// <summary>High FPS physics fix as an isolated vault module.</summary>
public sealed class PhysicsModule : IVaultModule, IModuleCommandHandler
{
    private const string OriginalPluginInternalName = "HighFpsPhysicsPlugin";

    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu physics", "Open the High FPS Physics settings in the vault."),
        new("/azu physics on|off|t", "Enable, disable or toggle the physics fix."),
        new("/azu physics help", "Show the High FPS Physics command help."),
    ];

    private ModuleContext? _context;
    private PhysicsSettings? _settings;
    private PhysicsFix? _fix;
    private string? _settingsImportError;
    private bool _suspended;
    private bool _enabledBeforeConflict;
    private long _nextConflictCheck;
    private bool _disposed;

    public PhysicsModule(ModuleMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Metadata = metadata;
    }

    public ModuleMetadata Metadata { get; }

    public void Initialize(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _context = context;
        var (settings, _, settingsImportError) = PhysicsSettingsImporter.LoadOrImport(context);
        _settingsImportError = settingsImportError;
        _settings = settings;
        _settings.SaveTo(context.Settings);
        _fix = new PhysicsFix(context, _settings.TargetFps);

        context.SubscribeFrameworkUpdate(OnFrameworkUpdate);
        RefreshConflictState(force: true);

        if (_settings.EnableOnStartup && !_suspended && _fix.IsAvailable)
            _fix.SetEnabled(true);

        if (!_fix.IsAvailable)
            context.PluginLog.Warning($"High FPS Physics is unavailable: {_fix.Error}");
    }

    public void DrawSettings()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_fix is null || _settings is null)
            return;

        if (!string.IsNullOrWhiteSpace(_settingsImportError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
                ImGui.TextWrapped($"Original High FPS Physics settings import: {_settingsImportError}");
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 165f / 255f, 0f, 1f)))
        {
            ImGui.TextWrapped("This feature may cause brief visual errors in cutscenes.");
            ImGui.TextWrapped("If you experience issues, disable it.");
        }

        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));

        if (_suspended)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
            {
                ImGui.TextWrapped(
                    "The original High FPS Physics plugin is active. This module is paused until the " +
                    "original plugin is unloaded.");
            }

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        if (!_fix.IsAvailable)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
                ImGui.TextWrapped(_fix.Error ?? "The physics fix is unavailable in this game version.");
            return;
        }

        using (Widgets.BeginSettingsTable("##physicsTable", 260f))
        {
            Widgets.Row("Physics fix", "Runs the game's physics update once per configured physics frame.", () =>
            {
                ImGui.BeginDisabled(_suspended);
                try
                {
                    var enabled = _fix.IsEnabled;
                    if (ImGui.Button(enabled ? "Disable##physics" : "Enable##physics"))
                        _fix.SetEnabled(!enabled);
                }
                finally
                {
                    ImGui.EndDisabled();
                }
            });

            Widgets.Row("Physics FPS", "Target refresh rate of the physics simulation. Default is 60.", () =>
            {
                var target = _settings.TargetFps;
                if (ImGui.SliderFloat(
                        "##physicsFps",
                        ref target,
                        PhysicsSettings.MinTargetFps,
                        PhysicsSettings.MaxTargetFps,
                        "%.0f"))
                {
                    _settings.TargetFps = target;
                    _settings.Normalize();
                    _fix.RecalculateExpectedFrametime(_settings.TargetFps);
                    SaveSettings();
                }
            });

            var startup = _settings.EnableOnStartup;
            if (Widgets.ToggleRow("Enable on startup", "Enable the physics fix when the module starts.", ref startup))
            {
                _settings.EnableOnStartup = startup;
                SaveSettings();
            }

            Widgets.ValueRow("Status", _fix.IsEnabled ? "Enabled" : "Disabled");
        }
    }

    public void ExecuteCommand(string arguments)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_fix is null)
            return;

        var command = arguments?.Trim().ToUpperInvariant() ?? string.Empty;
        switch (command)
        {
            case "":
                VaultUi.ShowModule(Metadata.Id);
                return;
            case "ON":
                Enable();
                return;
            case "OFF":
                Disable();
                return;
            case "T":
                if (_fix.IsEnabled)
                    Disable();
                else
                    Enable();
                return;
            case "HELP":
                Print("High FPS Physics commands:");
                Print("/azu physics - Open the settings in the vault");
                Print("/azu physics on - Enable the physics fix");
                Print("/azu physics off - Disable the physics fix");
                Print("/azu physics t - Toggle the physics fix");
                return;
            default:
                PrintError("Invalid usage: /azu physics [on|off|t|help]");
                return;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _fix?.Dispose();
    }

    private void Enable()
    {
        if (_suspended)
        {
            PrintError("The original High FPS Physics plugin is active. Unload it first.");
            return;
        }

        _fix?.SetEnabled(true);
        Print("Physics modification enabled.");
    }

    private void Disable()
    {
        // A disable while the original plugin is loaded must not be undone when it unloads.
        _enabledBeforeConflict = false;
        _fix?.SetEnabled(false);
        Print("Physics modification disabled.");
    }

    private void OnFrameworkUpdate()
    {
        RefreshConflictState(force: false);
        _fix?.Update();
    }

    private void RefreshConflictState(bool force)
    {
        if (_context is null || _fix is null)
            return;

        var now = Environment.TickCount64;
        if (!force && now < _nextConflictCheck)
            return;

        _nextConflictCheck = now + 1000;
        var conflict = _context.PluginInterface.InstalledPlugins.Any(plugin =>
            plugin.IsLoaded
            && string.Equals(plugin.InternalName, OriginalPluginInternalName, StringComparison.Ordinal));
        if (conflict == _suspended)
            return;

        _suspended = conflict;
        if (conflict)
        {
            _enabledBeforeConflict = _fix.IsEnabled;
            if (_fix.IsEnabled)
                _fix.SetEnabled(false);
            _context.PluginLog.Warning(
                "The original High FPS Physics plugin is active. The vault's physics fix is paused.");
        }
        else if (_enabledBeforeConflict)
        {
            _enabledBeforeConflict = false;
            _fix.SetEnabled(true);
            _context.PluginLog.Information(
                "The original High FPS Physics plugin is no longer active. The vault's physics fix resumes.");
        }
    }

    private void SaveSettings()
    {
        if (_settings is null || _context is null)
            return;

        _settings.SaveTo(_context.Settings);
        _context.SaveSettings();
    }

    private void Print(string message) => _context?.ChatGui.Print($"[{Plugin.DisplayName}] {message}");

    private void PrintError(string message) => _context?.ChatGui.PrintError($"[{Plugin.DisplayName}] {message}");
}

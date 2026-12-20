// Source of this module:
// - Module id: no-clippy
// - Feature name: NoClippy
// - Plugin: NoClippy
// - Original author: UnknownX7
// - Repository: this source tree (privately maintained, no upstream tracking)
// - Reviewed version: 0.5.0.24
// - Reviewed commit: local-snapshot-2026-12-16
// - Upstream files: NoClippy.cs, Game.cs, Configuration.cs, Modules/AnimationLock.cs, Modules/Stats.cs, Modules/Modules.cs, Structures/ActionManager.cs
// - Adaptation: Privately maintained Vault module. The action/cast/packet hooks and animation-lock compensation are instance-owned; settings and controls live in the Vault module card, and the standalone /noclippy command is replaced by /azu noclippy. Status prediction is omitted because upstream ships it disabled, and chat-log output is routed to the Dalamud log.
using AzusSecretVault.Core;
using AzusSecretVault.NoClippy;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.Modules;

/// <summary>NoClippy's animation-lock compensation and encounter stats as a vault module.</summary>
public sealed class NoClippyModule : IVaultModule, IModuleCommandHandler
{
    private const string OriginalPluginInternalName = "NoClippy";

    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu noclippy", "Open the NoClippy settings in the vault."),
        new("/azu noclippy on|off|t", "Enable, disable or toggle animation lock compensation."),
        new("/azu noclippy dry", "Toggle the dry run mode."),
        new("/azu noclippy help", "Show the NoClippy command help."),
    ];

    private ModuleContext? _context;
    private NoClippySettings? _settings;
    private string? _settingsImportError;
    private NoClippyGame? _game;
    private NoClippyAutomation? _automation;
    private bool _suspended;
    private long _nextConflictCheck;
    private bool _disposed;

    public NoClippyModule(ModuleMetadata metadata)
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
        var (settings, _, settingsImportError) = NoClippySettingsImporter.LoadOrImport(context);
        _settingsImportError = settingsImportError;
        _settings = settings;
        _settings.SaveTo(context.Settings);
        _game = new NoClippyGame(context);
        _automation = new NoClippyAutomation(context, _settings, _game, SaveSettings);
        _automation.Enable();

        context.SubscribeFrameworkUpdate(OnFrameworkUpdate);
        RefreshConflictState(force: true);
    }

    public void DrawSettings()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_settings is null || _automation is null)
            return;

        if (_suspended)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
            {
                ImGui.TextWrapped(
                    "The original NoClippy plugin is active. This module pauses its animation lock " +
                    "compensation until the original plugin is unloaded.");
            }

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        if (!string.IsNullOrWhiteSpace(_settingsImportError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
                ImGui.TextWrapped($"Original NoClippy settings import: {_settingsImportError}");
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        Widgets.SectionHeader(FontAwesomeIcon.Bolt, "Animation lock");
        using (Widgets.BeginSettingsTable("##noClippyTable", 260f))
        {
            var enabled = _settings.EnableAnimLockComp;
            if (Widgets.ToggleRow(
                    "Enable animation lock reduction",
                    "Simulates around 10 ms ping when the game applies an animation lock.",
                    ref enabled))
            {
                _settings.EnableAnimLockComp = enabled;
                SaveSettings();
            }

            var dryRun = _settings.EnableDryRun;
            if (Widgets.ToggleRow(
                    "Dry run",
                    "Logs and calculates, but never overwrites the in-game animation lock.",
                    ref dryRun))
            {
                _settings.EnableDryRun = dryRun;
                _automation?.ResetAnticheatLatch();
                SaveSettings();
            }

            var logging = _settings.EnableLogging;
            if (Widgets.ToggleRow("Enable logging", "Write detailed adjustment messages to the Dalamud log.",
                    ref logging))
            {
                _settings.EnableLogging = logging;
                SaveSettings();
            }

            Widgets.ValueRow("Dry run active", _automation?.IsDryRunEnabled == true ? "Yes" : "No");
        }

        Widgets.SectionHeader(FontAwesomeIcon.ChartLine, "Statistics");
        using (Widgets.BeginSettingsTable("##noClippyStatsTable", 260f))
        {
            Widgets.ValueRow(
                "Reduced lock time",
                TimeSpan.FromSeconds(_settings.TotalAnimationLockReduction)
                    .ToString(@"d\:hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture));
            Widgets.ValueRow(
                "Actions adjusted",
                _settings.TotalActionsReduced.ToString(System.Globalization.CultureInfo.InvariantCulture));

            var encounterStats = _settings.EnableEncounterStats;
            if (Widgets.ToggleRow(
                    "Encounter stats",
                    "Track clipping and wasted GCD time while in combat.",
                    ref encounterStats))
            {
                _settings.EnableEncounterStats = encounterStats;
                SaveSettings();
            }

            var statsLogging = _settings.EnableEncounterStatsLogging;
            if (Widgets.ToggleRow(
                    "Log individual clips",
                    "Write every detected GCD clip and wasted GCD to the Dalamud log.",
                    ref statsLogging))
            {
                _settings.EnableEncounterStatsLogging = statsLogging;
                SaveSettings();
            }

            Widgets.Row("Recorded animation locks", null, () =>
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(
                    _settings.AnimationLocks.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                ImGui.SameLine();
                if (ImGui.Button("Reset##noClippyResetLocks"))
                {
                    _settings.AnimationLocks.Clear();
                    SaveSettings();
                }
            });

            Widgets.Row("Statistics", null, () =>
            {
                if (ImGui.Button("Reset##noClippyResetStats"))
                {
                    _settings.ResetStatistics();
                    SaveSettings();
                }
            });
        }
    }

    public void ExecuteCommand(string arguments)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_settings is null)
            return;

        var command = arguments?.Trim().ToUpperInvariant() ?? string.Empty;
        switch (command)
        {
            case "":
                VaultUi.ShowModule(Metadata.Id);
                return;
            case "ON":
                _settings.EnableAnimLockComp = true;
                SaveSettings();
                Print("Animation lock compensation enabled.");
                return;
            case "OFF":
                _settings.EnableAnimLockComp = false;
                SaveSettings();
                Print("Animation lock compensation disabled.");
                return;
            case "T":
            case "TOGGLE":
                _settings.EnableAnimLockComp = !_settings.EnableAnimLockComp;
                SaveSettings();
                Print($"Animation lock compensation {(_settings.EnableAnimLockComp ? "enabled" : "disabled")}.");
                return;
            case "DRY":
            case "D":
                _settings.EnableDryRun = !_settings.EnableDryRun;
                _automation?.ResetAnticheatLatch();
                SaveSettings();
                Print($"Dry run {(_settings.EnableDryRun ? "enabled" : "disabled")}.");
                return;
            case "HELP":
                Print("NoClippy commands:");
                Print("/azu noclippy - Open the settings in the vault");
                Print("/azu noclippy on - Enable animation lock compensation");
                Print("/azu noclippy off - Disable animation lock compensation");
                Print("/azu noclippy t - Toggle animation lock compensation");
                Print("/azu noclippy dry - Toggle dry run");
                return;
            default:
                PrintError("Invalid usage: /azu noclippy [on|off|t|dry|help]");
                return;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        // The learned animation locks and statistics live in memory and are normally only
        // flushed on area changes; persist them before the module goes away.
        SaveSettings();
        _automation?.Dispose();
        _automation = null;
        _game?.Dispose();
        _game = null;
    }

    private void OnFrameworkUpdate()
    {
        RefreshConflictState(force: false);
        _game?.Update();
    }

    private void RefreshConflictState(bool force)
    {
        if (_context is null || _automation is null)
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
            _automation.Disable();
            _context.PluginLog.Warning(
                "The original NoClippy plugin is active. The vault's animation lock compensation is paused.");
        }
        else
        {
            _automation.Enable();
            _context.PluginLog.Information(
                "The original NoClippy plugin is no longer active. The vault's animation lock compensation resumes.");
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

// Source of this module:
// - Module id: ping-display
// - Feature name: Ping Display
// - Plugin: PingPlugin
// - Original author: karashiiro
// - Repository: this source tree (privately maintained, no upstream tracking)
// - Reviewed version: 2.11.1.0
// - Reviewed commit: local-snapshot-2026-12-16
// - Upstream files: PingPlugin/PingPlugin.cs, PingPlugin/PingConfiguration.cs, PingPlugin/PingUI.cs, PingPlugin/GameAddressDetectors/*, PingPlugin/PingTrackers/*
// - Adaptation: Privately maintained Vault module. TCP-table/client-state address detection and the RTT loop are instance-owned; the monitor and graph windows, the DTR bar entry and the settings live inside the Vault, IPC, languages and alternate tracker backends are intentionally omitted, and the /ping commands are replaced by /azu ping.
using AzusSecretVault.Core;
using AzusSecretVault.Ping;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace AzusSecretVault.Modules;

/// <summary>Ping monitor and graph as an isolated vault module.</summary>
public sealed class PingModule : IVaultModule, IModuleCommandHandler
{
    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu ping", "Open the Ping settings in the vault."),
        new("/azu ping monitor", "Show or hide the ping monitor."),
        new("/azu ping graph", "Show or hide the ping graph."),
        new("/azu ping reset", "Reset the ping window positions."),
        new("/azu ping help", "Show the Ping command help."),
    ];

    private ModuleContext? _context;
    private PingSettings? _settings;
    private PingMonitor? _monitor;
    private PingWindows? _windows;
    private Dalamud.Game.Gui.Dtr.IDtrBarEntry? _dtrEntry;
    private string? _dtrError;
    private bool _disposed;

    public PingModule(ModuleMetadata metadata)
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
        var (settings, _, _) = PingSettingsImporter.LoadOrImport(context);
        _settings = settings;
        _settings.SaveTo(context.Settings);
        _monitor = new PingMonitor(context, _settings);
        _monitor.Start();
        _windows = new PingWindows(_settings, _monitor);

        try
        {
            _dtrEntry = context.DtrBar.Get("Azu Ping");
            _dtrEntry.Shown = false;
            _dtrEntry.Tooltip = "Ping – click to open the settings.";
            // Without an OnClick handler the server info bar entry is not clickable.
            _dtrEntry.OnClick = _ => VaultUi.ShowModule(Metadata.Id);
        }
#pragma warning disable CA1031 // A taken DTR title must not disable the rest of the ping module.
        catch (Exception ex)
        {
            _dtrError = ex.Message;
            context.PluginLog.Error(ex, "Ping could not acquire its server info bar entry.");
        }
#pragma warning restore CA1031

        context.SubscribeUiDraw(OnUiDraw);
        context.SubscribeFrameworkUpdate(OnFrameworkUpdate);
    }

    public void DrawSettings()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_settings is null || _monitor is null)
            return;

        if (!string.IsNullOrWhiteSpace(_dtrError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
                ImGui.TextWrapped($"Server info bar: {_dtrError}");
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        var snapshot = _monitor.GetSnapshot();
        Widgets.SectionHeader(FontAwesomeIcon.Wifi, "Ping");
        using (Widgets.BeginSettingsTable("##pingDisplayTable", 260f))
        {
            Widgets.ValueRow("Server", snapshot.ServerAddress);
            Widgets.ValueRow(
                "Last / average",
                $"{snapshot.LastRtt} ms / {snapshot.AverageRtt.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} ms");
            Widgets.ValueRow("Status", snapshot.Errored ? "No response" : "Measuring");
        }

        Widgets.SectionHeader(FontAwesomeIcon.WindowRestore, "Windows");
        using (Widgets.BeginSettingsTable("##pingWindowTable", 260f))
        {
            var monitor = _settings.MonitorIsVisible;
            if (Widgets.ToggleRow("Show monitor", "Floating ping monitor.", ref monitor))
            {
                _settings.MonitorIsVisible = monitor;
                SaveSettings();
            }

            var graph = _settings.GraphIsVisible;
            if (Widgets.ToggleRow("Show graph", "Floating ping graph.", ref graph))
            {
                _settings.GraphIsVisible = graph;
                SaveSettings();
            }

            var locked = _settings.LockWindows;
            if (Widgets.ToggleRow("Lock windows", "Prevent the windows from being dragged.", ref locked))
            {
                _settings.LockWindows = locked;
                SaveSettings();
            }

            var clickThrough = _settings.ClickThrough;
            if (Widgets.ToggleRow("Click through", "Ignore window clicks and pass them to the game.", ref clickThrough))
            {
                _settings.ClickThrough = clickThrough;
                SaveSettings();
            }

            var hideInCutscenes = _settings.HideOverlaysDuringCutscenes;
            if (Widgets.ToggleRow("Hide during cutscenes", "Hide both windows during cutscene events.",
                    ref hideInCutscenes))
            {
                _settings.HideOverlaysDuringCutscenes = hideInCutscenes;
                SaveSettings();
            }

            var serverBar = _settings.ShowInServerBar;
            if (Widgets.ToggleRow(
                    "Show in server info bar",
                    "Also display the ping in the DTR bar; click the entry to open these settings.",
                    ref serverBar))
            {
                _settings.ShowInServerBar = serverBar;
                if (!serverBar && _dtrEntry is not null)
                    _dtrEntry.Shown = false;
                SaveSettings();
            }

            if (_settings.ShowInServerBar)
            {
                var barLast = _settings.ServerBarDisplayLast;
                if (Widgets.ToggleRow("Server bar: last ping", "Show the latest measured ping.", ref barLast))
                {
                    _settings.ServerBarDisplayLast = barLast;
                    SaveSettings();
                }

                var barAverage = _settings.ServerBarDisplayAverage;
                if (Widgets.ToggleRow("Server bar: average ping", "Show the average ping.", ref barAverage))
                {
                    _settings.ServerBarDisplayAverage = barAverage;
                    SaveSettings();
                }
            }

            Widgets.Row("Window positions", null, () =>
            {
                if (ImGui.Button("Reset##pingResetPositions"))
                {
                    _settings.ResetWindowPositions();
                    if (_windows is not null)
                    {
                        _windows.ResetMonitorPosition = true;
                        _windows.ResetGraphPosition = true;
                    }

                    SaveSettings();
                }
            });
        }

        Widgets.SectionHeader(FontAwesomeIcon.Eye, "Display");
        using (Widgets.BeginSettingsTable("##pingDisplayOptionsTable", 260f))
        {
            var minimal = _settings.MinimalDisplay;
            if (Widgets.ToggleRow("Minimal display", "One-line monitor without the server address.", ref minimal))
            {
                _settings.MinimalDisplay = minimal;
                SaveSettings();
            }

            var hideAverage = _settings.HideAveragePing;
            if (Widgets.ToggleRow("Hide average ping", "Only show the latest measured ping.", ref hideAverage))
            {
                _settings.HideAveragePing = hideAverage;
                SaveSettings();
            }

            var hideLast = _settings.HideLastPing;
            if (Widgets.ToggleRow("Hide last ping", "Only show the average ping.", ref hideLast))
            {
                _settings.HideLastPing = hideLast;
                SaveSettings();
            }

            var hideErrors = _settings.HideErrors;
            if (Widgets.ToggleRow("Hide errors", "Do not expand the monitor when a ping has no response.", ref hideErrors))
            {
                _settings.HideErrors = hideErrors;
                SaveSettings();
            }

            Widgets.Row("Recorded pings", "Number of pings kept for the average and graph.", () =>
            {
                var queueSize = _settings.PingQueueSize;
                if (ImGui.InputInt("##pingQueueSize", ref queueSize))
                {
                    _settings.PingQueueSize = queueSize;
                    _settings.Normalize();
                    SaveSettings();
                }
            });

            Widgets.Row("Monitor opacity", "Background opacity of the ping monitor.", () =>
            {
                var alpha = _settings.MonitorBgAlpha;
                if (ImGui.SliderFloat("##pingMonitorAlpha", ref alpha, 0f, 1f, "%.2f"))
                {
                    _settings.MonitorBgAlpha = alpha;
                    _settings.Normalize();
                    SaveSettings();
                }
            });

            Widgets.Row("Monitor color", "Color of the ping monitor text.", () =>
            {
                var color = _settings.MonitorFontColor;
                ImGui.SetNextItemWidth(Theme.Px(160f));
                if (ImGui.ColorEdit4("##pingMonitorColor", ref color, ImGuiColorEditFlags.NoInputs))
                {
                    _settings.MonitorFontColor = color;
                    SaveSettings();
                }
            });

            Widgets.Row("Error color", "Color of the error text.", () =>
            {
                var color = _settings.MonitorErrorFontColor;
                ImGui.SetNextItemWidth(Theme.Px(160f));
                if (ImGui.ColorEdit4("##pingErrorColor", ref color, ImGuiColorEditFlags.NoInputs))
                {
                    _settings.MonitorErrorFontColor = color;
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

        var command = arguments?.Trim() ?? string.Empty;
        switch (command.ToUpperInvariant())
        {
            case "":
                VaultUi.ShowModule(Metadata.Id);
                return;
            case "MONITOR":
                _settings.MonitorIsVisible = !_settings.MonitorIsVisible;
                SaveSettings();
                Print($"Ping monitor {(_settings.MonitorIsVisible ? "shown" : "hidden")}.");
                return;
            case "GRAPH":
                _settings.GraphIsVisible = !_settings.GraphIsVisible;
                SaveSettings();
                Print($"Ping graph {(_settings.GraphIsVisible ? "shown" : "hidden")}.");
                return;
            case "RESET":
                _settings.ResetWindowPositions();
                if (_windows is not null)
                {
                    _windows.ResetMonitorPosition = true;
                    _windows.ResetGraphPosition = true;
                }

                SaveSettings();
                Print("Ping window positions reset.");
                return;
            case "HELP":
                Print("Ping commands:");
                Print("/azu ping - Open the settings in the vault");
                Print("/azu ping monitor - Show or hide the ping monitor");
                Print("/azu ping graph - Show or hide the ping graph");
                Print("/azu ping reset - Reset the window positions");
                return;
            default:
                PrintError("Invalid usage: /azu ping [monitor|graph|reset|help]");
                return;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _dtrEntry?.Dispose();
        _dtrEntry = null;
        _monitor?.Dispose();
        _monitor = null;
    }

    private void OnUiDraw()
    {
        try
        {
            _windows?.Draw();
        }
#pragma warning disable CA1031 // Overlay drawing must never escape into Dalamud's UI draw callbacks.
        catch (Exception ex)
        {
            _context?.PluginLog.Error(ex, "Ping could not draw its windows.");
        }
#pragma warning restore CA1031
    }

    private void OnFrameworkUpdate()
    {
        if (_context is null || _windows is null)
            return;

        _windows.SetCutsceneActive(
            _context.Condition[ConditionFlag.WatchingCutscene]
            || _context.Condition[ConditionFlag.WatchingCutscene78]
            || _context.Condition[ConditionFlag.OccupiedInCutSceneEvent]);

        UpdateDtrBar(_monitor?.GetSnapshot() ?? default);
    }

    private void UpdateDtrBar(PingSnapshot snapshot)
    {
        if (_dtrEntry is null || _settings is null)
            return;

        _dtrEntry.Shown = _settings.ShowInServerBar;
        if (!_settings.ShowInServerBar)
            return;

        var parts = new List<string>(2);
        if (_settings.ServerBarDisplayLast)
            parts.Add($"{snapshot.LastRtt}ms");
        if (_settings.ServerBarDisplayAverage)
            parts.Add($"{snapshot.AverageRtt.ToString("0", System.Globalization.CultureInfo.InvariantCulture)}ms");

        _dtrEntry.Text = string.Join("/", parts);
        var width = 0;
        if (_settings.ServerBarDisplayLast)
            width += 55;
        if (_settings.ServerBarDisplayAverage)
            width += 55;
        _dtrEntry.MinimumWidth = (ushort)width;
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

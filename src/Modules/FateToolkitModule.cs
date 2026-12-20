// Source of this module:
// - Module id: fate-toolkit
// - Feature name: Fate Tool Kit (Date With Destiny)
// - Plugin: Automaton
// - Original author: Jaksuhn
// - Repository: https://github.com/Jaksuhn/ffxiv-bundleoftweaks
// - Reviewed version: 0.0
// - Reviewed commit: 2ab8e3d630acbef87fa91baeb7140c5f32176d09
// - Upstream files: Tweaks/FateToolKit/FateToolKit.cs, Tweaks/FateToolKit/FateToolKitWindow.cs, Tweaks/FateToolKit/FateToolKitTask.cs, Tweaks/FateToolKit/FateGrindMode.cs, TweakSystem/Tweak.cs
// - Adaptation: Vault module. The FATE tracker window, filters, sort order, blacklist, grind-mode selection, relic zone-item modes and BossMod obstacle-map generation were ported with Vault services. The automation can run either on the module's own frame loop or on the bundled clib task engine (libs/clib, optional setting); the Yokai grind mode is not ported. The upstream /dwd and /vfate commands become /azu fate.

using AzusSecretVault.Core;
using AzusSecretVault.FateToolkit;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.Modules;

/// <summary>A FATE tracker with optional FATE automation, ported from CBT's Fate Tool Kit.</summary>
internal sealed class FateToolkitModule : IVaultModule, IModuleCommandHandler
{
    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu fate", "Open the Fate Tool Kit settings in the vault."),
        new("/azu fate window", "Show or hide the FATE tracker window."),
        new("/azu fate run <count>", "Run FATE automation until the given number of FATEs completed."),
        new("/azu fate stop", "Stop the FATE automation."),
        new("/azu fate help", "Show the Fate Tool Kit command help."),
    ];

    private ModuleContext? _context;
    private FateToolkitSettings _settings = new();
    private FateToolkitGrind? _grind;
    private FateToolkitWindow? _window;
    private FateToolkitIpc? _ipc;
    private ExcelSheet<Fate>? _fateSheet;
    private bool _disposed;

    public FateToolkitModule(ModuleMetadata metadata)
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
        _fateSheet = context.DataManager.GetExcelSheet<Fate>();

        FateToolkitSettingsImporter.ImportOnce(context);
        _settings = FateToolkitSettings.Load(context.Settings);

        _ipc = new FateToolkitIpc(context);
        _grind = new FateToolkitGrind(context, _settings, _ipc, LookupFateName);
        _window = new FateToolkitWindow(context, _settings, _grind, _ipc, LookupFateName, SaveSettings);

        context.SubscribeFrameworkUpdate(OnFrameworkUpdate);
        context.SubscribeUiDraw(OnUiDraw);
        context.SubscribeTerritoryChanged(_ => _grind?.OnTerritoryChanged());
        context.SubscribeAddonEvent(AddonEvent.PostSetup, "FateReward", (_, _) => _grind?.OnFateReward());
    }

    public void DrawSettings()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_context is null || _grind is null || _window is null)
            return;

        if (ImGui.Button(_window.Visible ? "Hide FATE tracker##fateToggleWindow" : "Show FATE tracker##fateToggleWindow"))
            _window.Toggle();

        ImGui.SameLine();
        if (ImGui.Button(_grind.Running ? "Stop automation##fateStop" : "Start automation##fateStart"))
            _grind.Toggle();

        ImGui.SameLine();
        ImGui.TextDisabled($"State: {_grind.CurrentState}");

        DrawFilters();
        DrawSortOrder();
        DrawBlacklist();
        DrawIntegrations();
    }

    private void DrawFilters()
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("FATE filters");

        using (Widgets.BeginSettingsTable("##fateFilters", 260f))
        {
            DrawInt("Max duration (seconds)", nameof(FateToolkitSettings.MaxDuration), 0, 3600, _settings.MaxDuration, value => _settings.MaxDuration = value);
            DrawInt("Min time remaining (seconds)", nameof(FateToolkitSettings.MinTimeRemaining), 0, 3600, _settings.MinTimeRemaining, value => _settings.MinTimeRemaining = value);
            DrawInt("Max progress (%)", nameof(FateToolkitSettings.MaxProgress), 1, 100, _settings.MaxProgress, value => _settings.MaxProgress = value);
            DrawInt("Min level", nameof(FateToolkitSettings.MinLevel), 1, 100, _settings.MinLevel, value => _settings.MinLevel = value);
            DrawInt("Max level", nameof(FateToolkitSettings.MaxLevel), 1, 100, _settings.MaxLevel, value => _settings.MaxLevel = value);

            var displayName = _settings.DisplayNameFormat;
            ImGui.SetNextItemWidth(220f);
            if (ImGui.InputText("Display format##fateDisplayFormat", ref displayName, 200))
            {
                _settings.DisplayNameFormat = displayName;
                SaveSettings();
            }
        }
    }

    private void DrawInt(string label, string key, int min, int max, int value, Action<int> apply)
    {
        ImGui.SetNextItemWidth(140f);
        var copy = value;
        if (!ImGui.InputInt($"{label}##fate_{key}", ref copy))
            return;

        apply(Math.Clamp(copy, min, max));
        SaveSettings();
    }

    private void DrawSortOrder()
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Sort order");
        ImGui.TextDisabled("Order used when selecting the next FATE.");

        for (var i = 0; i < _settings.SortOrder.Count; i++)
        {
            ImGui.PushID($"fateSort_{i}");
            var entry = _settings.SortOrder[i];

            ImGui.SetNextItemWidth(160f);
            if (ImGui.BeginCombo("##criteria", entry.Criteria.ToString()))
            {
                foreach (var criteria in Enum.GetValues<FateSortCriteria>())
                {
                    if (!ImGui.Selectable(criteria.ToString(), criteria == entry.Criteria))
                        continue;

                    entry.Criteria = criteria;
                    SaveSettings();
                }

                ImGui.EndCombo();
            }

            ImGui.SameLine();
            var descending = entry.Descending;
            if (ImGui.Checkbox("Descending", ref descending))
            {
                entry.Descending = descending;
                SaveSettings();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Up") && i > 0)
            {
                (_settings.SortOrder[i - 1], _settings.SortOrder[i]) = (_settings.SortOrder[i], _settings.SortOrder[i - 1]);
                SaveSettings();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Down") && i < _settings.SortOrder.Count - 1)
            {
                (_settings.SortOrder[i + 1], _settings.SortOrder[i]) = (_settings.SortOrder[i], _settings.SortOrder[i + 1]);
                SaveSettings();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Remove"))
            {
                _settings.SortOrder.RemoveAt(i);
                SaveSettings();
            }

            ImGui.PopID();
        }

        if (ImGui.Button("Add criterion##fateAddSort"))
        {
            _settings.SortOrder.Add(new FateSortOrder { Criteria = FateSortCriteria.Progress, Descending = true });
            SaveSettings();
        }

        ImGui.SameLine();
        if (ImGui.Button("Reset##fateResetSort"))
        {
            _settings.SortOrder = FateToolkitSettings.DefaultSortOrder();
            SaveSettings();
        }
    }

    private void DrawBlacklist()
    {
        ImGui.Spacing();
        var count = _settings.Blacklist.Sum(entry => entry.Value.Count) + _settings.BlacklistedRules.Count;
        ImGui.TextUnformatted($"Blacklist: {count.ToString(CultureInfo.InvariantCulture)} entries");
        ImGui.TextDisabled("Right-click a FATE in the tracker to blacklist or unblacklist it.");

        if (count == 0)
            return;

        if (!ImGui.Button("Clear blacklist##fateClearBlacklist"))
            return;

        _settings.Blacklist.Clear();
        _settings.BlacklistedRules.Clear();
        SaveSettings();
    }

    private void DrawIntegrations()
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Automation");

        using (Widgets.BeginSettingsTable("##fateAutomation", 260f))
        {
            var swapZones = _settings.SwapZones;
            if (Widgets.ToggleRow("Swap zones when no FATEs remain", "Uses Lifestream IPC when it is available.", ref swapZones))
            {
                _settings.SwapZones = swapZones;
                SaveSettings();
            }

            var useClib = _settings.UseClibEngine;
            if (Widgets.ToggleRow(
                    "Use clib task engine",
                    "Runs the automation through the bundled clib task engine instead of the frame loop. Restarts the automation when changed.",
                    ref useClib))
            {
                _settings.UseClibEngine = useClib;
                SaveSettings();
                if (_grind is { Running: true })
                {
                    _grind.Stop();
                    _grind.Start();
                }
            }

            var spendGemstones = _settings.SpendGemstones;
            if (Widgets.ToggleRow("Spend gemstones (Gemstones mode)", "Requires a gemstone spending plugin; currently only tracked.", ref spendGemstones))
            {
                _settings.SpendGemstones = spendGemstones;
                SaveSettings();
            }

            var enableAi = _settings.EnableBossModAi;
            if (Widgets.ToggleRow(
                    "Enable BossMod AI while running",
                    "Turns BossMod's AI on when the automation starts and restores its previous state when it stops.",
                    ref enableAi))
            {
                _settings.EnableBossModAi = enableAi;
                SaveSettings();
            }

            Widgets.Row("BossMod preset during FATEs", "Preset activated while fighting a FATE.", () =>
            {
                var preset = _settings.BossModPreset;
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                if (!ImGui.InputText("##fateBossModPreset", ref preset, 200))
                    return;

                _settings.BossModPreset = preset;
                SaveSettings();
            });
        }
    }

    public void ExecuteCommand(string arguments)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var command = arguments?.Trim() ?? string.Empty;
        var separator = command.IndexOf(' ', StringComparison.Ordinal);
        var verb = (separator < 0 ? command : command[..separator]).ToUpperInvariant();
        var rest = separator < 0 ? string.Empty : command[(separator + 1)..].Trim();

        switch (verb)
        {
            case "":
                VaultUi.ShowModule(Metadata.Id);
                return;
            case "WINDOW":
                _window?.Toggle();
                return;
            case "RUN" when int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) && count > 0:
                _grind?.RunUntil(count);
                Print($"FATE automation running until {count} completed FATEs.");
                return;
            case "STOP":
                _grind?.Stop();
                Print("FATE automation stopped.");
                return;
            case "HELP":
                Print("Fate Tool Kit commands:");
                Print("/azu fate - Open the settings in the vault");
                Print("/azu fate window - Show or hide the FATE tracker");
                Print("/azu fate run <count> - Run until the given number of FATEs completed");
                Print("/azu fate stop - Stop the automation");
                return;
            default:
                PrintError("Invalid usage: /azu fate [window|run <count>|stop|help]");
                return;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_window is not null)
            _window.Visible = false;
        _grind?.Dispose();
        _grind = null;
        _window = null;
        _ipc = null;
    }

    private void OnFrameworkUpdate()
    {
        try
        {
            _grind?.Update();
        }
#pragma warning disable CA1031 // A frame-level failure must remain isolated to this module.
        catch (Exception ex)
        {
            _context?.PluginLog.Error(ex, "The Fate Tool Kit module failed during its update cycle.");
        }
#pragma warning restore CA1031
    }

    private void OnUiDraw() => _window?.Draw();

    private string LookupFateName(uint id)
    {
        if (_fateSheet is { } sheet && sheet.TryGetRow(id, out var row))
            return row.Name.ToString();
        return $"FATE {id.ToString(CultureInfo.InvariantCulture)}";
    }

    private void SaveSettings()
    {
        if (_context is null)
            return;

        _settings.SaveTo(_context.Settings);
        _context.SaveSettings();
    }

    private void Print(string message) => _context?.ChatGui.Print($"[{Plugin.DisplayName}] {message}");

    private void PrintError(string message) => _context?.ChatGui.PrintError($"[{Plugin.DisplayName}] {message}");
}

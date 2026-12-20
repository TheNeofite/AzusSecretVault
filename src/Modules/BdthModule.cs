// Source of this module:
// - Module id: bdth-housing
// - Feature name: BDTH Housing Tools
// - Plugin: BDTHPlugin
// - Original author: LeonBlade
// - Repository: https://github.com/LeonBlade/BDTHPlugin
// - Reviewed version: 1.7.4.2
// - Reviewed commit: 0723f057cba2b8be97ed8f8aa9e2a9d6beef676d
// - Upstream files: Plugin.cs, PluginMemory.cs, AtkManager.cs, Configuration.cs, Structs.cs, Util.cs, Anywheres/PlaceAnywhere.cs, Anywheres/ShowcaseAnywhere.cs, Interface/Gizmo.cs, Interface/PluginUI.cs, Interface/Components/ItemControls.cs, Interface/Windows/MainWindow.cs, Interface/Windows/FurnitureList.cs, Interface/Windows/DebugWindow.cs
// - Adaptation: Instance-owned port of BDTHPlugin 1.7.4.2 with isolated module settings, inline vault controls plus original-style floating controls, furnishing list and debug windows, an /azu bdth command instead of /bdth, ownership-checked Place Anywhere patches and conflict suspension while the original plugin is active.
using AzusSecretVault.Bdth;
using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using Dalamud.Game.ClientState.Conditions;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace AzusSecretVault.Modules;

/// <summary>Burning Down the House's complete housing toolkit as an isolated vault module.</summary>
public sealed unsafe class BdthModule : IVaultModule, IModuleCommandHandler, IModuleOpenHandler
{
    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu bdth", "Toggle the Burning Down the House controls window."),
        new("/azu bdth list", "Toggle the indoor furnishing list window."),
        new("/azu bdth debug", "Toggle the BDTH debug window."),
        new("/azu bdth reset", "Reset the BDTH controls window position."),
        new("/azu bdth x y z [rotation]", "Set the selected item's position; rotation is in radians."),
        new("/azu bdth help", "Show the BDTH command help."),
    ];

    private readonly BdthSettings _settings = new();
    private ModuleContext? _context;
    private BdthFurnishingCatalog? _catalog;
    private BdthAtkManager? _atk;
    private BdthMemory? _memory;
    private BdthPlacementPatches? _patches;
    private BdthGizmo? _gizmo;
    private BdthUi? _ui;
    private string? _settingsImportError;
    private bool _originalBdthActive;
    private bool _conflictActive;
    private bool _suspendedForConflict;
    private long _nextConflictRetry;
    private bool _disposed;

    public BdthModule(ModuleMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Metadata = metadata;
    }

    public ModuleMetadata Metadata { get; }

    public void Initialize(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(_disposed, this);

        EnsureOriginalBdthIsNotActive(context);
        _context = context;

        var (loadedSettings, importedOriginalSettings, settingsImportError) =
            BdthSettingsImporter.LoadOrImport(context);
        _settingsImportError = settingsImportError;
        CopySettings(loadedSettings, _settings);
        if (importedOriginalSettings)
        {
            context.PluginLog.Information(
                "The original BDTHPlugin settings were imported into the vault's BDTH module. " +
                "This one-time import will not run again.");
        }

        _catalog = BdthFurnishingCatalog.Load(context);
        _atk = new BdthAtkManager(context);
        _memory = new BdthMemory(context, _settings, _atk);
        _patches = new BdthPlacementPatches(context);
        _gizmo = new BdthGizmo(context, _memory, _settings);
        _ui = new BdthUi(context, _settings, _memory, _atk, _patches, _gizmo, _catalog);

        if (_settings.PlaceAnywhere)
        {
            try
            {
                _patches.SetEnabled(true);
            }
#pragma warning disable CA1031 // Missing Place Anywhere signatures must not disable the remaining BDTH features.
            catch (Exception ex)
            {
                _ui.PlaceAnywhereError = ex.Message;
                context.PluginLog.Error(ex, "BDTH could not enable Place Anywhere during module startup.");
            }
#pragma warning restore CA1031
        }

        var imGuiContext = ImGui.GetCurrentContext();
        if (!imGuiContext.IsNull)
            ImGuizmo.SetImGuiContext(imGuiContext);

        context.SubscribeFrameworkUpdate(OnFrameworkUpdate);
        context.SubscribeUiDraw(OnUiDraw);
        context.SubscribeConditionChange(OnConditionChange);
        context.SubscribeActivePluginsChanged(OnActivePluginsChanged);
    }

    public void DrawSettings()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_conflictActive)
        {
            ImGui.TextColored(new System.Numerics.Vector4(1f, 0.35f, 0.35f, 1f),
                _originalBdthActive
                    ? "The original BDTHPlugin is active."
                    : "BDTH recovery is blocked.");
            ImGui.TextWrapped(
                _originalBdthActive
                    ? _suspendedForConflict
                        ? "This vault module has suspended its Place Anywhere patches and housing controls because " +
                          "the original plugin uses the same native code patches. Disable or unload the original " +
                          "BDTHPlugin to allow this module to resume."
                        : "The vault module detected the original BDTHPlugin, but its Place Anywhere patches could " +
                          "not be suspended consistently. The module will keep retrying; do not use either " +
                          "implementation until the Dalamud log confirms that suspension succeeded."
                    : "The original BDTHPlugin is no longer active, but the vault module could not restore its " +
                      "patch baseline consistently. It remains suspended and will keep retrying recovery.");
            return;
        }

        if (!string.IsNullOrWhiteSpace(_settingsImportError))
        {
            ImGui.TextColored(new System.Numerics.Vector4(1f, 0.35f, 0.35f, 1f),
                $"Original BDTH settings import: {_settingsImportError}");
        }

        _ui?.Draw();
    }

    /// <summary>Toggles the original-style small BDTH controls window for /azu bdth.</summary>
    public void Open() => ExecuteCommand(string.Empty);

    public void ExecuteCommand(string arguments)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_conflictActive)
        {
            PrintError(
                "The original BDTHPlugin conflicts with the vault's BDTH module. " +
                "Disable or unload the original plugin before using this module.");
            return;
        }

        var command = BdthCommandParser.Parse(arguments);
        switch (command.Kind)
        {
            case BdthCommandKind.Open:
                _ui?.ToggleMainWindow();
                return;
            case BdthCommandKind.List:
                if (_ui is null)
                    return;
                if (!_ui.TryToggleFurnishingListWindow(out var listError)
                    && !string.IsNullOrWhiteSpace(listError))
                {
                    PrintError(listError);
                }

                return;
            case BdthCommandKind.Debug:
                _ui?.ToggleDebugWindow();
                return;
            case BdthCommandKind.Reset:
                _ui?.RequestResetMainWindow();
                _ui?.ResetPanelState();
                return;
            case BdthCommandKind.Help:
                PrintHelp();
                return;
            case BdthCommandKind.Position:
                ExecutePositionCommand(command);
                return;
            default:
                PrintError(command.Error ?? "Invalid usage: /azu bdth [list|debug|reset|help|x y z [rotation]]");
                return;
        }
    }

#pragma warning disable CA1065 // Cleanup failures must remain visible to ModuleManager.
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        var errors = new List<Exception>();
        var originalBdthActive = _context is not null && IsOriginalBdthActive(_context);
        _originalBdthActive = originalBdthActive;

        // During a conflict the patches were already handed back to the original plugin, so
        // disposing the patch objects must not overwrite the original plugin's active state.
        TryCleanup(() => _patches?.Dispose(), errors);

        if (!originalBdthActive)
        {
            TryCleanup(() => _atk?.RestoreVisibility(), errors);
        }

        _memory?.ResetTransientState();

        if (errors.Count > 0)
            throw new AggregateException("One or more BDTH cleanup operations failed.", errors);
    }
#pragma warning restore CA1065

    private void OnFrameworkUpdate()
    {
        if (_disposed)
            return;

        try
        {
            ProcessConflictState();
            if (_conflictActive)
                return;

            _memory?.Update();
        }
#pragma warning disable CA1031 // A frame-level failure must remain isolated to this module.
        catch (Exception ex)
        {
            _context?.PluginLog.Error(ex, "The BDTH module failed during its update cycle.");
        }
#pragma warning restore CA1031
    }

    private void OnUiDraw()
    {
        if (_disposed || _conflictActive)
            return;

        try
        {
            _gizmo?.Draw();
        }
#pragma warning disable CA1031 // Gizmo drawing must never escape into Dalamud's UI draw callbacks.
        catch (Exception ex)
        {
            _context?.PluginLog.Error(ex, "The BDTH module failed while drawing its overlay.");
        }
#pragma warning restore CA1031

        try
        {
            _ui?.DrawWindows();
        }
#pragma warning disable CA1031 // Floating window drawing must never escape into Dalamud's UI draw callbacks.
        catch (Exception ex)
        {
            _context?.PluginLog.Error(ex, "The BDTH module failed while drawing its windows.");
        }
#pragma warning restore CA1031
    }

    private void OnConditionChange(ConditionFlag flag, bool value)
    {
        if (_disposed || _conflictActive)
            return;

        try
        {
            if (_settings.AutoVisible && flag == ConditionFlag.UsingHousingFunctions)
                _ui?.SetMainWindowOpen(value);
        }
#pragma warning disable CA1031 // Auto-open must never escape into Dalamud's event callback.
        catch (Exception ex)
        {
            _context?.PluginLog.Error(ex, "BDTH could not auto-open its vault card.");
        }
#pragma warning restore CA1031
    }

    private void OnActivePluginsChanged()
    {
        if (_disposed)
            return;

        try
        {
            ProcessConflictState();
        }
#pragma warning disable CA1031 // Conflict handling must remain isolated to this module.
        catch (Exception ex)
        {
            _context?.PluginLog.Error(ex, "BDTH could not process the active-plugin conflict state.");
        }
#pragma warning restore CA1031
    }

    private void ProcessConflictState()
    {
        if (_context is null)
            return;

        var originalBdthActive = IsOriginalBdthActive(_context);
        _originalBdthActive = originalBdthActive;

        if (originalBdthActive)
        {
            if (!_conflictActive)
            {
                _conflictActive = true;
                _suspendedForConflict = false;
                _nextConflictRetry = 0;
                _ui?.OnConflictStarted();
                _context.PluginLog.Information(
                    "The original BDTHPlugin became active. The vault's BDTH module is entering conflict suspension.");
            }

            if (_suspendedForConflict)
                return;

            var now = Stopwatch.GetTimestamp();
            if (now < _nextConflictRetry)
                return;

            if (TrySuspendForConflict())
            {
                _suspendedForConflict = true;
                _nextConflictRetry = 0;
                _context.PluginLog.Information(
                    "The vault's BDTH module suspended its Place Anywhere patches and housing controls " +
                    "because the original BDTHPlugin is active.");
            }
            else
            {
                _nextConflictRetry = now + (Stopwatch.Frequency * 2);
            }

            return;
        }

        if (!_conflictActive)
            return;

        var retryNow = Stopwatch.GetTimestamp();
        if (retryNow < _nextConflictRetry)
            return;

        if (TryResumeAfterConflict())
        {
            _conflictActive = false;
            _suspendedForConflict = false;
            _nextConflictRetry = 0;
            _context.PluginLog.Information(
                "The original BDTHPlugin is no longer active; the vault's BDTH module resumed consistently.");
        }
        else
        {
            _nextConflictRetry = retryNow + (Stopwatch.Frequency * 2);
        }
    }

    private bool TrySuspendForConflict()
    {
        if (_context is null)
            return false;

        var errors = new List<Exception>();
        // Hand the locations over instead of restoring them: the original plugin has just
        // written its own patch bytes, which look exactly like ours.
        TryCleanup(() => _patches?.Relinquish(), errors);
        if (errors.Count > 0)
        {
            _context.PluginLog.Error(
                new AggregateException("BDTH conflict suspension failed.", errors),
                "BDTH could not suspend its Place Anywhere patches after the original plugin became active. " +
                "The module will keep retrying.");
            return false;
        }

        _memory?.ResetTransientState();
        return true;
    }

    private bool TryResumeAfterConflict()
    {
        if (_context is null)
            return false;

        if (_patches is not null)
        {
            var errors = new List<Exception>();
            TryCleanup(() => _patches.RestoreBaseline(), errors);
            if (errors.Count > 0)
            {
                _context.PluginLog.Error(
                    new AggregateException("BDTH conflict recovery failed.", errors),
                    "BDTH could not restore its patch baseline after the original plugin was unloaded. " +
                    "The module will keep retrying.");
                return false;
            }

            if (_settings.PlaceAnywhere)
            {
                try
                {
                    _patches.SetEnabled(true);
                    if (_ui is not null)
                        _ui.PlaceAnywhereError = null;
                }
#pragma warning disable CA1031 // The other BDTH features can still resume when Place Anywhere is unavailable.
                catch (Exception ex)
                {
                    if (_ui is not null)
                        _ui.PlaceAnywhereError = ex.Message;
                    _context.PluginLog.Error(
                        ex,
                        "BDTH could not re-enable Place Anywhere after the conflict ended.");
                }
#pragma warning restore CA1031
            }
        }

        _memory?.ResetTransientState();
        return true;
    }

    private void ExecutePositionCommand(BdthCommand command)
    {
        if (_memory is null)
            return;

        var structure = _memory.HousingStructure;
        if (structure == null
            || structure->ActiveItem == null
            || !_memory.CanEditItem())
        {
            PrintError("Select a housing item in Rotate mode before setting its position.");
            return;
        }

        _memory.Position = command.Position;
        _memory.WritePosition(command.Position);

        if (command.RotationRadians is not float radians)
            return;

        var rotation = _memory.ReadRotation();
        rotation.Y = radians * (180f / MathF.PI);
        _memory.Rotation = rotation;
        _memory.WriteRotation(rotation);
    }

    private void PrintHelp()
    {
        Print("BDTH commands:");
        Print("/azu bdth - Toggle the Burning Down the House controls window");
        Print("/azu bdth list - Toggle the indoor furnishing list window");
        Print("/azu bdth debug - Toggle the BDTH debug window");
        Print("/azu bdth reset - Reset the BDTH controls window position");
        Print("/azu bdth x y z [rotation] - Set the selected item's position; rotation is in radians");
        Print("/azu bdth help - Show this help");
    }

    private void Print(string message) => _context?.ChatGui.Print($"[{Plugin.DisplayName}] {message}");

    private void PrintError(string message) => _context?.ChatGui.PrintError($"[{Plugin.DisplayName}] {message}");

    private static void EnsureOriginalBdthIsNotActive(ModuleContext context)
    {
        if (IsOriginalBdthActive(context))
        {
            throw new InvalidOperationException(
                "The original BDTHPlugin is active. Disable or unload it before enabling the vault's BDTH module; " +
                "both implementations patch the same housing placement code.");
        }
    }

    private static bool IsOriginalBdthActive(ModuleContext context)
        => context.PluginInterface.InstalledPlugins.Any(plugin =>
            plugin.IsLoaded
            && string.Equals(plugin.InternalName, "BDTHPlugin", StringComparison.OrdinalIgnoreCase));

    private static void CopySettings(BdthSettings source, BdthSettings target)
    {
        target.UseGizmo = source.UseGizmo;
        target.DoSnap = source.DoSnap;
        target.Drag = source.Drag;
        target.SortByDistance = source.SortByDistance;
        target.AutoVisible = source.AutoVisible;
        target.PlaceAnywhere = source.PlaceAnywhere;
        target.DisplayFurnishingList = source.DisplayFurnishingList;
        target.DisplayInventory = source.DisplayInventory;
        target.Normalize();
    }

    private static bool TryCleanup(Action cleanup, List<Exception> errors)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        ArgumentNullException.ThrowIfNull(errors);

#pragma warning disable CA1031 // Every cleanup operation must run, even if an earlier one fails.
        try
        {
            cleanup();
            return true;
        }
        catch (Exception ex)
        {
            errors.Add(ex);
            return false;
        }
#pragma warning restore CA1031
    }
}

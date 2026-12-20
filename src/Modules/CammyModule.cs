// Source of this module:
// - Module id: cammy-camera
// - Feature name: Cammy Camera
// - Plugin: Cammy
// - Original author: UnknownX7
// - Repository: https://github.com/UnknownX7/Cammy
// - Reviewed version: v2.1.1.2
// - Reviewed commit: c9895b2ca7a4d285aa967be46a2963cbaddd7282
// - Upstream files: Cammy.cs, Configuration.cs, Game.cs, FreeCam.cs, PresetManager.cs, IPC.cs, PluginUI.cs; Hypostasis commit c230760c7bbc85a6e37b8477012dcd92ab700dc7
// - Adaptation: Complete instance-owned port of Cammy v2.1.1.2 and the required Hypostasis subset (commit c230760c7bbc85a6e37b8477012dcd92ab700dc7), including Free Cam, camera hooks, presets and inline vault settings; the upstream QoL Bar IPC integration is intentionally omitted.
using AzusSecretVault.Core;
using AzusSecretVault.Cammy;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AzusSecretVault.Modules;

/// <summary>The complete Cammy camera feature hosted as one independently switchable module.</summary>
public sealed unsafe class CammyModule : IVaultModule, IModuleCommandHandler
{
    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu cammy", "Open the Cammy settings in the vault."),
        new("/azu cammy preset <name>", "Apply a preset; omit the name to clear the override."),
        new("/azu cammy zoom <amount>", "Set the current zoom."),
        new("/azu cammy fov <amount>", "Set the current field of view."),
        new("/azu cammy spectate", "Toggle focus/soft-target spectating."),
        new("/azu cammy nocollide", "Toggle camera collision."),
        new("/azu cammy freecam", "Toggle Free Cam."),
        new("/azu cammy help", "Show the Cammy command help."),
    ];

    private readonly CammySettings _settings;
    private CammyGame? _game;
    private CammyPresetManager? _presetManager;
    private CammyFreeCam? _freeCam;
    private CammySettingsUi? _settingsUi;
    private ModuleContext? _context;
    private bool _didLogin;
    private bool _pendingDefaultCapture;
    private bool _pendingLoginPresetApplication;
    private string? _settingsImportError;
    private bool _originalCammyActive;
    private bool _conflictActive;
    private bool _suspendedForConflict;
    private bool _recoveryClearPending;
    private long _nextRecoveryClearAttempt;
    private bool _disposed;

    public CammyModule(ModuleMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Metadata = metadata;
        _settings = new CammySettings();
    }

    public ModuleMetadata Metadata { get; }

    public void Initialize(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _context = context;
        var (loadedSettings, importedOriginalSettings, settingsImportError) =
            CammySettingsImporter.LoadOrImport(context);
        _settingsImportError = settingsImportError;
        CopySettings(loadedSettings, _settings);
        if (importedOriginalSettings)
        {
            context.PluginLog.Information(
                "The original Cammy settings were imported into the vault's Cammy module. " +
                "This one-time import will not run again.");
        }

        if (!IsOriginalCammyActive(context)
            && !CammyPatchRecovery.TryRestore(
                context.Configuration,
                context.SaveSettings,
                out var recoveryError))
        {
            throw new InvalidOperationException(
                $"The previous camera collision conflict could not be recovered: {recoveryError}");
        }

        EnsureOriginalCammyIsNotActive(context);

        var game = new CammyGame(context);
        var presetManager = new CammyPresetManager(context, game, _settings);
        var freeCam = new CammyFreeCam(context, game, presetManager, _settings);

        game.PresetManager = presetManager;
        game.FreeCam = freeCam;
        game.Initialize();

        _game = game;
        _presetManager = presetManager;
        _freeCam = freeCam;
        _settingsUi = new CammySettingsUi(
            context,
            _settings,
            game,
            presetManager,
            freeCam);

        RestorePresetOverride();

        // Default capture requires main-thread game state and is performed on the first
        // framework update (or after the next login) instead of during initialization.
        _pendingDefaultCapture = true;
        game.SetCameraCollisionDisabled(_settings.EnableCameraNoClippy);

        context.SubscribeFrameworkUpdate(OnUpdate);
        context.SubscribeLogin(OnLogin);
        context.SubscribeActivePluginsChanged(OnActivePluginsChanged);
    }

    public void DrawSettings()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_conflictActive)
        {
            ImGui.TextColored(new System.Numerics.Vector4(1f, 0.35f, 0.35f, 1f),
                _originalCammyActive
                    ? "The original Cammy plugin is active."
                    : "Cammy recovery is blocked.");
            ImGui.TextWrapped(
                _originalCammyActive
                    ? _suspendedForConflict
                        ? "This vault module has suspended its camera hooks and Free Cam because the original " +
                          "plugin uses the same native hooks and collision patch. Disable or unload the original " +
                          "Cammy plugin to allow this module to resume."
                        : "The vault module detected the original Cammy plugin, but its hooks could not be " +
                          "suspended consistently. The module will keep retrying; do not use either camera " +
                          "implementation until the Dalamud log confirms that suspension succeeded."
                    : "The original Cammy plugin is no longer active, but the vault module could not restore its " +
                      "hook and patch state consistently. It remains suspended and will keep retrying recovery.");
            return;
        }

        if (!string.IsNullOrWhiteSpace(_settingsImportError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new System.Numerics.Vector4(1f, 0.35f, 0.35f, 1f)))
                ImGui.TextWrapped($"Original Cammy settings import: {_settingsImportError}");
        }

        _settingsUi?.Draw();
    }

    public void ExecuteCommand(string arguments)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_conflictActive)
        {
            PrintError(
                "The original Cammy plugin conflicts with the vault's Cammy module. " +
                "Disable or unload the original plugin before using this module.");
            return;
        }

        var input = arguments?.Trim() ?? string.Empty;
        if (input.Length == 0)
        {
            VaultUi.ShowModule(Metadata.Id);
            return;
        }

        var separator = input.IndexOf(' ', StringComparison.Ordinal);
        var command = separator < 0 ? input : input[..separator];
        var remainder = separator < 0 ? string.Empty : input[(separator + 1)..].Trim();

        switch (command.ToUpperInvariant())
        {
            case "PRESET":
                ExecutePresetCommand(remainder);
                return;
            case "ZOOM":
                ExecuteZoomCommand(remainder);
                return;
            case "FOV":
                ExecuteFovCommand(remainder);
                return;
            case "SPECTATE":
                ExecuteSpectateCommand();
                return;
            case "NOCOLLIDE":
                ExecuteNoCollisionCommand();
                return;
            case "FREECAM":
                ExecuteFreeCamCommand();
                return;
            case "HELP":
                PrintHelp();
                return;
            default:
                PrintError("Invalid usage: /azu cammy [help|preset|zoom|fov|spectate|nocollide|freecam]");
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
        var originalCammyActive = _context is not null && IsOriginalCammyActive(_context);
        _originalCammyActive = originalCammyActive;
        if (originalCammyActive)
        {
            _conflictActive = true;
            if (_game is not null)
                _game.ConflictActive = true;
        }

        // Refresh before any Free Cam cleanup. The game may already have replaced the camera,
        // and the stale pointer must never be dereferenced by the cleanup path.
        TryCleanup(() => _game?.RefreshNativePointers(), errors);

        if (originalCammyActive)
        {
            // Suspend the vault implementation before transferring the collision baseline. The
            // transfer is persisted first, so the original baseline remains recoverable even
            // if this module or the whole plugin is reloaded during the conflict.
            TryCleanup(() => _freeCam?.Suspend(preserveCollisionPatch: true), errors);
            TryCleanup(() => _game?.Suspend(), errors);
            TryCleanup(() => _game?.RelinquishCollisionPatch(), errors);
        }

        TryCleanup(() => _freeCam?.Dispose(), errors);

        if (!originalCammyActive)
        {
            // Even if a previous conflict recovery failed, the original plugin is gone now.
            // The refreshed pointer was validated before restoring the default.
            TryCleanup(() => _presetManager?.ApplyDefaultPreset(), errors);
        }

        TryCleanup(() => _presetManager?.DisableCameraPresets(), errors);

        if (_conflictActive && !originalCammyActive)
        {
            var baselineRestored = false;
            if (_game is not null)
            {
                baselineRestored = TryCleanup(() => _game.RestoreCollisionPatchBaseline(), errors);
            }
            else if (_context is not null)
            {
                baselineRestored = TryCleanup(() =>
                {
                    if (!CammyPatchRecovery.TryRestore(
                            _context.Configuration,
                            _context.SaveSettings,
                            out var recoveryError))
                    {
                        throw new InvalidOperationException(recoveryError);
                    }
                }, errors);
            }
            else
            {
                errors.Add(new InvalidOperationException(
                    "The collision baseline cannot be restored without a module context."));
            }

            // Never discard the only durable baseline after a failed restore. The next module or
            // plugin start must be able to retry against the same old/new byte information.
            if (baselineRestored)
            {
                if (_game is not null)
                    _game.ConflictActive = false;

                if (_context is not null
                    && !CammyPatchRecovery.Clear(
                        _context.Configuration,
                        _context.SaveSettings,
                        out var recoveryError))
                {
                    errors.Add(new InvalidOperationException(recoveryError));
                }
            }
        }

        TryCleanup(() => _game?.Dispose(), errors);

        if (errors.Count > 0)
            throw new AggregateException("One or more Cammy cleanup operations failed.", errors);
    }
#pragma warning restore CA1065

    private void OnUpdate()
    {
        if (_disposed)
            return;

        try
        {
            // Native pointers are refreshed before conflict handling. The original plugin may
            // replace the world camera while it is active, and recovery must never apply a
            // preset through the stale pointer captured before the conflict.
            var cameraChanged = _game?.RefreshNativePointers() ?? (false, false);
            ProcessConflictState();
            if (_conflictActive)
                return;

            var loggedIn = _context?.IsLoggedIn == true;
            if (loggedIn != _didLogin)
            {
                if (!loggedIn)
                {
                    try
                    {
                        if (_freeCam?.Enabled == true && !_freeCam.IsMainMenuActive)
                            _freeCam.StopAfterCameraChange();
                    }
                    finally
                    {
                        // Even if another cleanup operation failed, logout must not be retried
                        // against a stale camera pointer on every following frame.
                        _didLogin = false;
                        _pendingDefaultCapture = true;
                        _pendingLoginPresetApplication = false;
                    }
                }
                else
                {
                    OnLogin();
                }
            }

            // A login callback can itself observe a camera replacement. Merge that change into
            // the pointer state before any preset is applied.
            var loginCameraChanged = _game?.RefreshNativePointers() ?? (false, false);
            cameraChanged = (
                cameraChanged.WorldCameraChanged || loginCameraChanged.WorldCameraChanged,
                cameraChanged.MenuCameraChanged || loginCameraChanged.MenuCameraChanged);

            if (cameraChanged.WorldCameraChanged)
            {
                try
                {
                    _freeCam?.StopAfterCameraChange();
                }
#pragma warning disable CA1031 // A failed Free Cam cleanup must not skip the new camera's preset.
                catch (Exception ex)
                {
                    _context?.PluginLog.Error(
                        ex,
                        "Cammy Free Cam could not complete its cleanup after the camera changed.");
                    PrintError($"Cammy Free Cam cleanup failed: {ex.Message}");
                }
#pragma warning restore CA1031

                // While the login/default capture is still pending, a replacement camera is
                // part of the login sequence. Reapply the selected preset with its login-only
                // start values instead of silently losing them. The stale Free Cam pointer has
                // already been discarded even if an independent cleanup step failed.
                _presetManager?.ApplyPreset(
                    _presetManager.CurrentPreset,
                    _pendingDefaultCapture);
            }

            if (_pendingLoginPresetApplication)
            {
                if (_presetManager?.ApplyFirstUnconditionalPreset(true) == true)
                    _pendingLoginPresetApplication = false;
            }

            _freeCam?.Update();
            _presetManager?.Update();

            if (_pendingDefaultCapture && _presetManager?.TryCaptureDefaultPresetWhenReady() == true)
                _pendingDefaultCapture = false;
        }
#pragma warning disable CA1031 // A frame-level failure must remain isolated to this module.
        catch (Exception ex)
        {
            _context?.PluginLog.Error(ex, "The Cammy module failed during its update cycle.");
            PrintError($"Cammy update failed: {ex.Message}");
        }
#pragma warning restore CA1031
    }

    private void OnLogin()
    {
        if (_didLogin)
            return;

        _didLogin = true;
        _pendingDefaultCapture = true;
        _pendingLoginPresetApplication = true;
        _game?.RefreshNativePointers();
        // A user-selected override survives a login; only the automatically applied preset is
        // reset so it can be re-evaluated for the new character/zone.
        _presetManager?.DisableCameraPresets(keepOverride: true);
        if (_presetManager?.ApplyFirstUnconditionalPreset(true) == true)
            _pendingLoginPresetApplication = false;
    }

    private void ExecutePresetCommand(string presetName)
    {
        if (_presetManager is null)
            return;

        if (presetName.Length == 0)
        {
            _presetManager.SetCurrentPreset(null);
            _settings.PresetOverrideIndex = -1;
            _settings.PresetOverrideName = string.Empty;
            PersistSettings();
            Print("Removed preset override.");
            return;
        }

        var preset = _settings.Presets.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, presetName, StringComparison.Ordinal));
        if (preset is null)
        {
            PrintError($"Failed to find preset \"{presetName}\".");
            return;
        }

        var applied = _presetManager.SetCurrentPreset(preset);
        _settings.PresetOverrideIndex = _settings.Presets.IndexOf(preset);
        _settings.PresetOverrideName = preset.Name;
        PersistSettings();

        if (!applied)
        {
            PrintError($"Preset \"{presetName}\" was selected, but the live camera is not available yet.");
            return;
        }

        Print($"Preset set to \"{presetName}\".");
    }

    private void RestorePresetOverride()
    {
        if (_presetManager is null)
            return;

        var preset = CammyPresetManager.ResolveSavedOverride(
            _settings.Presets,
            _settings.PresetOverrideIndex,
            _settings.PresetOverrideName);
        if (preset is null)
        {
            _settings.PresetOverrideIndex = -1;
            _settings.PresetOverrideName = string.Empty;
            return;
        }

        _presetManager.SetCurrentPreset(preset);
        _settings.PresetOverrideIndex = _settings.Presets.IndexOf(preset);
        _settings.PresetOverrideName = preset.Name;
    }

    private void ExecuteZoomCommand(string valueText)
    {
        if (!float.TryParse(valueText, NumberStyles.Float, CultureInfo.CurrentCulture, out var amount))
        {
            PrintError("Invalid zoom amount.");
            return;
        }

        var camera = _game?.WorldCamera;
        if (camera is null)
        {
            PrintError("The world camera is not available.");
            return;
        }

        camera->CurrentZoom = amount;
    }

    private void ExecuteFovCommand(string valueText)
    {
        if (!float.TryParse(valueText, NumberStyles.Float, CultureInfo.CurrentCulture, out var amount))
        {
            PrintError("Invalid FoV amount.");
            return;
        }

        var camera = _game?.WorldCamera;
        if (camera is null)
        {
            PrintError("The world camera is not available.");
            return;
        }

        camera->CurrentFoV = amount;
    }

    private void ExecuteSpectateCommand()
    {
        if (_game is null)
            return;

        _game.EnableSpectating = !_game.EnableSpectating;
        Print($"Spectating is now {(_game.EnableSpectating ? "enabled" : "disabled")}.");
    }

    private void ExecuteNoCollisionCommand()
    {
        if (_game is null || _context is null)
            return;

        _settings.EnableCameraNoClippy = !_settings.EnableCameraNoClippy;
        if (_freeCam?.Enabled != true)
            _game.SetCameraCollisionDisabled(_settings.EnableCameraNoClippy);

        PersistSettings();
        Print($"Camera collision is now {(_settings.EnableCameraNoClippy ? "disabled" : "enabled")}.");
    }

    private void ExecuteFreeCamCommand()
    {
        if (_freeCam is null)
            return;

        if (!_freeCam.Toggle())
            PrintError("Free Cam is not ready because the camera is unavailable or pending cleanup could not be completed.");
    }

    private void PrintHelp()
    {
        Print("Cammy commands:");
        Print("/azu cammy - Open the Cammy settings in the vault");
        Print("/azu cammy preset <name> - Apply a preset; omit the name to clear the override");
        Print("/azu cammy zoom <amount> - Set the current zoom");
        Print("/azu cammy fov <amount> - Set the current field of view");
        Print("/azu cammy spectate - Toggle focus/soft-target spectating");
        Print("/azu cammy nocollide - Toggle camera collision");
        Print("/azu cammy freecam - Toggle Free Cam");
    }

    private void PersistSettings()
    {
        if (_context is null)
            return;

        _settings.SaveTo(_context.Settings);
        if (!_context.SaveSettings())
            PrintError("The Cammy settings could not be saved. See the Dalamud log for details.");
    }

    private void Print(string message) => _context?.ChatGui.Print($"[{Plugin.DisplayName}] {message}");

    private void PrintError(string message) => _context?.ChatGui.PrintError($"[{Plugin.DisplayName}] {message}");

    private void OnActivePluginsChanged()
    {
        if (_disposed)
            return;

        try
        {
            // The conflicting plugin may have replaced the native camera while it loaded.
            // Refresh before suspending or recovering so no stale pointer is dereferenced.
            _game?.RefreshNativePointers();
            ProcessConflictState();
        }
#pragma warning disable CA1031 // Conflict handling must remain isolated to this module.
        catch (Exception ex)
        {
            _context?.PluginLog.Error(ex, "Cammy could not process the active-plugin conflict state.");
        }
#pragma warning restore CA1031
    }

    private void ProcessConflictState()
    {
        if (_context is null)
            return;

        var originalCammyActive = IsOriginalCammyActive(_context);
        _originalCammyActive = originalCammyActive;

        if (originalCammyActive)
        {
            // A new conflict can also begin while only the durable clear is pending. In that
            // case native vault hooks were already resumed and must be suspended again.
            if (!_conflictActive || _recoveryClearPending)
            {
                _conflictActive = true;
                _recoveryClearPending = false;
                _suspendedForConflict = false;
                _pendingDefaultCapture = true;
                _didLogin = _context.IsLoggedIn;
                if (_game is not null)
                    _game.ConflictActive = true;

                _context.PluginLog.Information(
                    "The original Cammy plugin became active. The vault's Cammy module is entering conflict suspension.");
            }

            if (!_suspendedForConflict)
                TrySuspendForConflict();
            return;
        }

        if (_recoveryClearPending)
        {
            TryClearPendingRecoveryState();
            return;
        }

        if (_conflictActive)
            TryResumeAfterConflict();
    }

    private void TrySuspendForConflict()
    {
        if (_context is null)
            return;

        var errors = new List<Exception>();
        TryCleanup(() => _freeCam?.Suspend(preserveCollisionPatch: true), errors);
        TryCleanup(() => _game?.Suspend(), errors);
        TryCleanup(() => _game?.RelinquishCollisionPatch(), errors);

        if (errors.Count > 0)
        {
            _suspendedForConflict = false;
            _context.PluginLog.Error(
                new AggregateException("Cammy conflict suspension failed.", errors),
                "Cammy could not suspend all native state after the original plugin became active. The module will keep retrying.");
            return;
        }

        _suspendedForConflict = true;
        _context.PluginLog.Information(
            "The vault's Cammy module suspended Free Cam and all native camera hooks because the original Cammy plugin is active.");
    }

    private void TryResumeAfterConflict()
    {
        if (_context is null)
            return;

        var errors = new List<Exception>();

        // The original may have disappeared before an earlier suspension completed. Finish Free
        // Cam and input cleanup first; camera/patch resume alone is not a consistent recovery.
        if (!_suspendedForConflict)
        {
            TryCleanup(() => _freeCam?.Suspend(preserveCollisionPatch: true), errors);
            TryCleanup(() => _game?.Suspend(), errors);
            if (errors.Count > 0)
            {
                _suspendedForConflict = false;
                _context.PluginLog.Error(
                    new AggregateException("Cammy conflict suspension did not complete before resume.", errors),
                    "Cammy could not finish suspending Free Cam and native hooks after the original plugin was unloaded. The module will keep retrying.");
                return;
            }

            _suspendedForConflict = true;
        }

        TryCleanup(() => _game?.ResumeFromConflict(_settings.EnableCameraNoClippy), errors);
        TryCleanup(() => _game?.RefreshNativePointers(), errors);

        if (errors.Count == 0 && _game?.WorldCamera is not null && _presetManager is not null)
        {
            TryCleanup(
                () =>
                {
                    if (!_presetManager.ApplyPreset(_presetManager.CurrentPreset, _pendingDefaultCapture))
                    {
                        throw new InvalidOperationException(
                            "The current camera could not receive the Cammy preset after conflict recovery.");
                    }
                },
                errors);
        }

        if (errors.Count > 0)
        {
            // Roll back both parts of the suspension. A failed camera/patch resume must not leave
            // Free Cam or input detours active either.
            TryCleanup(() => _freeCam?.Suspend(preserveCollisionPatch: true), errors);
            TryCleanup(() => _game?.Suspend(), errors);
            _suspendedForConflict = false;
            _context.PluginLog.Error(
                new AggregateException("Cammy conflict recovery failed.", errors),
                "Cammy could not restore a consistent native state after the original plugin was unloaded. The module will keep retrying.");
            return;
        }

        if (_game is not null)
            _game.ConflictActive = false;
        _suspendedForConflict = false;

        CammyPatchRecovery.MarkClearOnly(_context.Configuration);
        if (!CammyPatchRecovery.Clear(
                _context.Configuration,
                _context.SaveSettings,
                out var recoveryError))
        {
            // Native recovery succeeded, but the on-disk marker remains pending. Keep the module
            // in its visible recovery state and retry instead of losing track of the marker.
            _recoveryClearPending = true;
            _nextRecoveryClearAttempt = System.Diagnostics.Stopwatch.GetTimestamp()
                + (System.Diagnostics.Stopwatch.Frequency * 2);
            _context.PluginLog.Error(
                new InvalidOperationException(recoveryError),
                "Cammy resumed, but the completed camera collision recovery state could not be removed from the saved configuration. The clear will be retried.");
            return;
        }

        CompleteConflictResume();
    }

    private void TryClearPendingRecoveryState()
    {
        if (_context is null)
            return;

        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (now < _nextRecoveryClearAttempt)
            return;

        CammyPatchRecovery.MarkClearOnly(_context.Configuration);
        if (!CammyPatchRecovery.Clear(
                _context.Configuration,
                _context.SaveSettings,
                out _))
        {
            _nextRecoveryClearAttempt = now + (System.Diagnostics.Stopwatch.Frequency * 2);
            return;
        }

        _recoveryClearPending = false;
        CompleteConflictResume();
    }

    private void CompleteConflictResume()
    {
        _conflictActive = false;
        _suspendedForConflict = false;
        _recoveryClearPending = false;
        _pendingDefaultCapture = true;
        _context?.PluginLog.Information(
            "The original Cammy plugin is no longer active; the vault's Cammy module resumed consistently.");
    }

    private static void EnsureOriginalCammyIsNotActive(ModuleContext context)
    {
        if (IsOriginalCammyActive(context))
        {
            throw new InvalidOperationException(
                "The original Cammy plugin is active. Disable or unload it before enabling the vault's Cammy module; " +
                "both implementations use the same camera hooks and collision patch.");
        }
    }

    private static bool IsOriginalCammyActive(ModuleContext context)
        => context.PluginInterface.InstalledPlugins.Any(plugin =>
            plugin.IsLoaded
            && string.Equals(plugin.InternalName, "Cammy", StringComparison.OrdinalIgnoreCase));

    private static void CopySettings(CammySettings source, CammySettings target)
    {
        target.Presets = source.Presets;
        target.PresetOverrideIndex = source.PresetOverrideIndex;
        target.PresetOverrideName = source.PresetOverrideName;
        target.EnableCameraNoClippy = source.EnableCameraNoClippy;
        target.DeathCamMode = source.DeathCamMode;
        target.EnableAdvancedFreeCamControls = source.EnableAdvancedFreeCamControls;
        target.FadeOutAdvancedFreeCamControls = source.FadeOutAdvancedFreeCamControls;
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

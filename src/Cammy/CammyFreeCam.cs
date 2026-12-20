using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.ImGuiNotification;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.Cammy;

/// <summary>The instance-owned Free Cam controller adapted from Cammy v2.1.1.2.</summary>
internal sealed unsafe class CammyFreeCam
{
    public const string ControlsString =
        "Additional Controls:\n" +
        "Shift (Hold) - Speed up\n" +
        "Zoom / Controller Zoom (Autorun + Look Up / Down) - Change Speed\n" +
        "Cycle through Enemies (Nearest to Farthest) / Controller Select HUD - Lock\n" +
        "Cycle through Enemies (Farthest to Nearest) / Controller Open Main Menu - Stop";

    private static readonly Dictionary<FreeCamBindings, uint> Keybindings = new()
    {
        [FreeCamBindings.Forward] = 321,
        [FreeCamBindings.Backward] = 322,
        [FreeCamBindings.Left] = 323,
        [FreeCamBindings.Left2] = 325,
        [FreeCamBindings.Right] = 324,
        [FreeCamBindings.Right2] = 326,
        [FreeCamBindings.Ascend] = 348,
        [FreeCamBindings.Ascend2] = 449,
        [FreeCamBindings.Descend] = 448,
        [FreeCamBindings.ToggleLock] = 366,
        [FreeCamBindings.EndFreeCam] = 367,
        [FreeCamBindings.ControllerAscend] = 5,
        [FreeCamBindings.ControllerDescend] = 2,
        [FreeCamBindings.ControllerToggleLock] = 433,
        [FreeCamBindings.ControllerAdjustSpeedModifier] = 17,
        [FreeCamBindings.ControllerEndFreeCam] = 35,
    };

    private static readonly string[] TitleAddons =
    [
        "_TitleRights",
        "_TitleRevision",
        "_TitleMenu",
        "_TitleLogo",
    ];

    private readonly ModuleContext _context;
    private readonly CammyGame _game;
    private readonly CammyPresetManager _presetManager;
    private readonly CammySettings _settings;
    private readonly CammyPresetSettings _freeCamPreset = new()
    {
        MinVRotation = -1.559f,
        MaxVRotation = 1.559f,
        MinZoom = 0.06f,
        MaxZoom = 0.06f,
        UseStartZoom = true,
        StartZoom = 0.06f,
        ZoomDelta = 0f,
    };

    private readonly List<(Vector3 Position, Vector2 Rotation)> _savedPositions = [];
    private readonly Dictionary<string, bool> _titleAddonVisibility = new(StringComparer.Ordinal);
    private CammyGameCamera* _gameCamera;
    private CammyLobbyCamera* _lobbyCamera;
    private nint _cameraAddress;
    private CammyPresetSettings? _previousActivePreset;
    private CammyPresetSettings? _previousPresetOverride;
    private Vector3 _position;
    private float _speed = 1f;
    private float _previousZoom;
    private float _previousFoV;
    private float _previousMinZoom;
    private float _previousMaxZoom;
    private float _previousMinFoV;
    private float _previousMaxFoV;
    private float _previousMinVRotation;
    private float _previousMaxVRotation;
    private float _previousTilt;
    private float _previousLookAtHeightOffset;
    private float _previousFoVDelta;
    private byte _previousLockPosition;
    private int _previousMode;
    private bool _locked;
    private bool _activeIsMainMenu;
    private bool _onDeath;
    private bool _onDeathActivated;
    private bool _movementDisableHeld;
    private bool _controlsDisplayed;
    private float _advancedControlsAlpha = 1f;
    private bool _cleanupPending;
    private bool _cleanupFailureLogged;
    private long _nextCleanupAttempt;
    private bool _disposed;

    public CammyFreeCam(
        ModuleContext context,
        CammyGame game,
        CammyPresetManager presetManager,
        CammySettings settings)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(presetManager);
        ArgumentNullException.ThrowIfNull(settings);

        _context = context;
        _game = game;
        _presetManager = presetManager;
        _settings = settings;
    }

    public bool Enabled => _gameCamera is not null;
    public bool IsMainMenuActive => _activeIsMainMenu;
    public Vector3 Position => _position;

    public static bool IsFreeCamInput(uint inputId) => Keybindings.ContainsValue(inputId);

    public bool Toggle(bool death = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var isMainMenu = !_context.IsLoggedIn;
        if (!Enabled)
            return Enable(isMainMenu, death);

        Disable(_activeIsMainMenu);
        return true;
    }

    public void Stop()
    {
        if (Enabled)
            Disable(_activeIsMainMenu);
    }

    public void StopAfterCameraChange()
    {
        if (Enabled)
            Disable(_activeIsMainMenu, allowCameraChange: true);
    }

    public void Update()
    {
        if (_disposed)
            return;

        // A replaced camera already made Free Cam inactive. Continue retrying any independent
        // cleanup that failed so input, movement and title state cannot remain stuck. Retries
        // are throttled and never throw from the frame loop.
        if (_cleanupPending && !Enabled)
            TryRecoverInactiveCleanup();

        if (_settings.DeathCamMode == CammyDeathCamSetting.FreeCam)
            CheckDeath();

        if (!Enabled)
            return;

        if (!IsActiveCameraCurrent())
        {
            Disable(_activeIsMainMenu, allowCameraChange: true);
            return;
        }

        if (_game.IsInputIdPressed(Keybindings[FreeCamBindings.ToggleLock])
            || _game.IsInputIdReleased(Keybindings[FreeCamBindings.ControllerToggleLock]))
        {
            _locked = !_locked;
            if (_locked)
            {
                ReleaseMovementLock();
                _game.SetInputBlockersEnabled(false);
            }
            else
            {
                _game.SetInputBlockersEnabled(true);
                AcquireMovementLock();
            }
        }

        var loggedIn = _context.IsLoggedIn;
        var shouldEnd = _game.IsInputIdPressed(Keybindings[FreeCamBindings.EndFreeCam])
            || _game.IsInputIdPressed(Keybindings[FreeCamBindings.ControllerEndFreeCam])
            || (loggedIn
                ? !_locked && !_movementDisableHeld
                : _context.GameGui.GetAddonByName<AtkUnitBase>("Title", 1) is null);

        if (shouldEnd)
        {
            Toggle();
            return;
        }

        if (_locked)
            return;

        var movement = Vector3.Zero;
        var analogInputX = _game.GetAxisInput(4) / 100f;
        if (analogInputX != 0f)
            movement.X = analogInputX;

        var analogInputZ = _game.GetAxisInput(3) / 100f;
        if (analogInputZ != 0f)
            movement.Z = -analogInputZ;

        if (_game.IsInputIdHeld(Keybindings[FreeCamBindings.Forward])
            || _game.IsInputIdHeld(36) && _game.IsInputIdHeld(37))
        {
            movement.X += 1f;
        }

        if (_game.IsInputIdHeld(Keybindings[FreeCamBindings.Backward]))
            movement.X -= 1f;

        if (_game.IsInputIdHeld(Keybindings[FreeCamBindings.Left])
            || _game.IsInputIdHeld(Keybindings[FreeCamBindings.Left2]))
        {
            movement.Z += 1f;
        }

        if (_game.IsInputIdHeld(Keybindings[FreeCamBindings.Right])
            || _game.IsInputIdHeld(Keybindings[FreeCamBindings.Right2]))
        {
            movement.Z -= 1f;
        }

        if (_game.IsInputIdHeld(Keybindings[FreeCamBindings.Ascend])
            || _game.IsInputIdHeld(Keybindings[FreeCamBindings.Ascend2])
            || _game.IsInputIdHeld(Keybindings[FreeCamBindings.ControllerAscend]))
        {
            movement.Y += 1f;
        }

        if (_game.IsInputIdHeld(Keybindings[FreeCamBindings.Descend])
            || _game.IsInputIdHeld(Keybindings[FreeCamBindings.ControllerDescend]))
        {
            movement.Y -= 1f;
        }

        var mouseWheelStatus = _game.GetMouseWheelStatus();
        if (mouseWheelStatus != 0)
            _speed = Math.Clamp(_speed * (1f + (0.2f * mouseWheelStatus)), 0.05f, 100f);

        if (_game.IsInputIdHeld(Keybindings[FreeCamBindings.ControllerAdjustSpeedModifier]))
        {
            var controllerSpeed = _game.GetAxisInput(6) / 100f;
            if (controllerSpeed >= 0.6f)
                _speed = Math.Clamp(_speed * (1f + (1.5f * (float)_context.UpdateDelta.TotalSeconds)), 0.05f, 100f);
            else if (controllerSpeed <= -0.6f)
                _speed = Math.Clamp(_speed * (1f - (1.5f * (float)_context.UpdateDelta.TotalSeconds)), 0.05f, 100f);
        }

        if (movement == Vector3.Zero)
            return;

        movement *= (float)_context.UpdateDelta.TotalSeconds * 20f * _speed;
        if (ImGui.GetIO().KeyShift)
            movement *= 10f;

        const float halfPi = MathF.PI / 2f;
        var horizontalAngle = _gameCamera->CurrentHRotation + halfPi;
        var verticalAngle = _gameCamera->CurrentVRotation;
        var direction = new Vector3(
            MathF.Cos(horizontalAngle) * MathF.Cos(verticalAngle),
            MathF.Sin(verticalAngle),
            -MathF.Sin(horizontalAngle) * MathF.Cos(verticalAngle));

        var amount = direction * movement.X;
        var x = amount.X + (movement.Z * MathF.Sin(_gameCamera->CurrentHRotation - halfPi));
        var y = amount.Y + movement.Y;
        var z = amount.Z + (movement.Z * MathF.Cos(_gameCamera->CurrentHRotation - halfPi));

        if (loggedIn)
        {
            _position.X += x;
            _position.Y += y;
            _position.Z += z;
        }
        else
        {
            if (_lobbyCamera is null)
                return;

            _gameCamera->LookAtX += x;
            _gameCamera->LookAtY = _lobbyCamera->LookAtY2 += y;
            _gameCamera->LookAtZ += z;
        }
    }

    public void DrawControls()
    {
        if (!Enabled || !_settings.EnableAdvancedFreeCamControls || _disposed)
            return;

        var fadeControls = _settings.FadeOutAdvancedFreeCamControls;
        if (fadeControls)
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, _advancedControlsAlpha);

        try
        {
            var regionMin = ImGui.GetCursorScreenPos();
            ImGui.TextUnformatted("Free Cam position");
            var position = _position;
            if (ImGui.DragFloat3("Position", ref position, 0.1f))
                _position = position;

            var rotation = new Vector2(
                float.RadiansToDegrees(_gameCamera->CurrentHRotation),
                float.RadiansToDegrees(_gameCamera->CurrentVRotation));
            if (ImGui.DragFloat2("Rotation", ref rotation, 0.1f))
            {
                _gameCamera->CurrentHRotation = float.DegreesToRadians(rotation.X);
                _gameCamera->CurrentVRotation = float.DegreesToRadians(rotation.Y);
            }

            if (ImGui.Button("Save position"))
                _savedPositions.Add((_position, rotation));

            ImGui.SameLine();
            if (ImGui.Button("Clear saved positions"))
                _savedPositions.Clear();

            if (_savedPositions.Count > 0)
            {
                ImGui.Separator();
                for (var i = 0; i < _savedPositions.Count; i++)
                {
                    var (savedPosition, savedRotation) = _savedPositions[i];
                    var clicked = ImGui.Selectable(
                        $"P: {savedPosition:F1} R: {savedRotation:F1}##cammyFreeCamPosition{i}");

                    if (ImGui.BeginPopupContextItem($"##cammyDeleteSavedPosition{i}"))
                    {
                        if (ImGui.Selectable("Delete saved position"))
                        {
                            _savedPositions.RemoveAt(i);
                            i--;
                        }

                        ImGui.EndPopup();
                    }

                    if (!clicked)
                        continue;

                    _position = savedPosition;
                    _gameCamera->CurrentHRotation = float.DegreesToRadians(savedRotation.X);
                    _gameCamera->CurrentVRotation = float.DegreesToRadians(savedRotation.Y);
                }
            }

            if (fadeControls)
            {
                var regionMax = ImGui.GetCursorScreenPos();
                var hovered = ImGui.IsMouseHoveringRect(regionMin, regionMax);
                _advancedControlsAlpha = hovered
                    ? 1f
                    : MathF.Max(_advancedControlsAlpha - (float)ImGui.GetIO().DeltaTime / 2f, 0.001f);
            }
        }
        finally
        {
            if (fadeControls)
                ImGui.PopStyleVar();
        }
    }

    public void Suspend(bool preserveCollisionPatch = false)
    {
        if (_disposed)
            return;

        if (Enabled)
        {
            // A camera may have been replaced before the original plugin conflict was detected.
            // In that case the stale pointer must not be dereferenced during suspension.
            Disable(_activeIsMainMenu, preserveCollisionPatch, allowCameraChange: true);
            return;
        }

        // If a previous changed-camera cleanup failed after discarding the pointer identity,
        // retry the remaining idempotent operations instead of treating suspension as complete.
        RetryInactiveCleanup();
    }

#pragma warning disable CA1065 // Cleanup failures must remain visible to ModuleManager.
    public void Dispose()
    {
        if (_disposed)
            return;

        var errors = new List<Exception>();
        TryCleanup(() =>
        {
            if (Enabled)
            {
                Disable(
                    _activeIsMainMenu,
                    preserveCollisionPatch: _game.ConflictActive,
                    allowCameraChange: true);
            }
        }, errors);
        TryCleanup(() => _game.SetInputBlockersEnabled(false), errors);
        TryCleanup(() => ReleaseMovementLock(), errors);
        TryCleanup(() => RestoreTitleAddons(), errors);

        _disposed = true;
        if (errors.Count > 0)
            throw new AggregateException("One or more Cammy Free Cam cleanup operations failed.", errors);
    }
#pragma warning restore CA1065

    private bool Enable(bool isMainMenu, bool death)
    {
        if (_cleanupPending && !TryRecoverInactiveCleanup())
            return false;

        var camera = isMainMenu ? _game.MenuCamera : _game.WorldCamera;
        if (camera is null)
            return false;

        var lobbyCamera = isMainMenu ? _game.LobbyCamera : null;
        if (isMainMenu && lobbyCamera is null)
            return false;

        var previousZoom = camera->CurrentZoom;
        var previousFoV = camera->CurrentFoV;
        var previousMinZoom = camera->MinZoom;
        var previousMaxZoom = camera->MaxZoom;
        var previousMinFoV = camera->MinFoV;
        var previousMaxFoV = camera->MaxFoV;
        var previousMinVRotation = camera->MinVRotation;
        var previousMaxVRotation = camera->MaxVRotation;
        var previousTilt = camera->Tilt;
        var previousLookAtHeightOffset = camera->LookAtHeightOffset;
        var previousMode = camera->Mode;
        var previousFoVDelta = _game.FoVDelta;
        var previousLockPosition = lobbyCamera != null ? lobbyCamera->LockPosition : (byte)0;
        var previousCollisionPatchEnabled = _game.IsCameraCollisionPatchEnabled;
        var previousActivePreset = _presetManager.ActivePreset;
        var previousPresetOverride = _presetManager.PresetOverride;
        var inputBlockersEnabled = false;
        var movementLockAcquired = false;

        try
        {
            _game.SetInputBlockersEnabled(true);
            inputBlockersEnabled = true;

            _freeCamPreset.MinFoV = camera->CurrentFoV;
            _freeCamPreset.MaxFoV = camera->CurrentFoV;
            _presetManager.ApplyPreset(_freeCamPreset, camera);
            camera->Mode = 1;
            _game.SetCameraCollisionDisabled(true);

            if (!isMainMenu)
            {
                AcquireMovementLock();
                movementLockAcquired = true;
            }
            else
            {
                lobbyCamera->LockPosition = 0;
                HideTitleAddons();
            }

            _gameCamera = camera;
            _lobbyCamera = lobbyCamera;
            _cameraAddress = (nint)camera;
            _activeIsMainMenu = isMainMenu;
            _locked = false;
            _speed = 1f;
            _position = new Vector3(camera->ViewX, camera->ViewY, camera->ViewZ);
            _onDeath = death;
            _previousZoom = previousZoom;
            _previousFoV = previousFoV;
            _previousMinZoom = previousMinZoom;
            _previousMaxZoom = previousMaxZoom;
            _previousMinFoV = previousMinFoV;
            _previousMaxFoV = previousMaxFoV;
            _previousMinVRotation = previousMinVRotation;
            _previousMaxVRotation = previousMaxVRotation;
            _previousTilt = previousTilt;
            _previousLookAtHeightOffset = previousLookAtHeightOffset;
            _previousFoVDelta = previousFoVDelta;
            _previousLockPosition = previousLockPosition;
            _previousMode = previousMode;
            _previousActivePreset = previousActivePreset;
            _previousPresetOverride = previousPresetOverride;
            _advancedControlsAlpha = 1f;

            if (!isMainMenu && !death && !_controlsDisplayed)
            {
                ShowControlsNotification();
                _controlsDisplayed = true;
            }

            return true;
        }
#pragma warning disable CA1031 // A failed activation must roll back every partial change.
        catch (Exception ex)
        {
            var rollbackErrors = new List<Exception>();
            TryCleanup(() =>
            {
                if (movementLockAcquired)
                    ReleaseMovementLock();
            }, rollbackErrors);
            TryCleanup(() => RestoreTitleAddons(), rollbackErrors);
            TryCleanup(() =>
            {
                camera->CurrentZoom = previousZoom;
                camera->InterpolatedZoom = previousZoom;
                camera->CurrentFoV = previousFoV;
                camera->MinZoom = previousMinZoom;
                camera->MaxZoom = previousMaxZoom;
                camera->MinFoV = previousMinFoV;
                camera->MaxFoV = previousMaxFoV;
                camera->MinVRotation = previousMinVRotation;
                camera->MaxVRotation = previousMaxVRotation;
                camera->Tilt = previousTilt;
                camera->LookAtHeightOffset = previousLookAtHeightOffset;
                camera->Mode = previousMode;
                if (lobbyCamera is not null)
                    lobbyCamera->LockPosition = previousLockPosition;
            }, rollbackErrors);
            TryCleanup(() => _game.RestoreFoVDelta(previousFoVDelta), rollbackErrors);
            TryCleanup(() => _game.SetCameraCollisionDisabled(previousCollisionPatchEnabled), rollbackErrors);
            TryCleanup(() => _presetManager.RestorePresetState(previousActivePreset, previousPresetOverride), rollbackErrors);
            TryCleanup(() =>
            {
                if (inputBlockersEnabled)
                    _game.SetInputBlockersEnabled(false);
            }, rollbackErrors);

            if (rollbackErrors.Count > 0)
            {
                throw new AggregateException(
                    "Cammy Free Cam activation failed and rollback was incomplete.",
                    new Exception[] { ex }.Concat(rollbackErrors));
            }

            _gameCamera = null;
            _lobbyCamera = null;
            _cameraAddress = nint.Zero;
            _locked = false;
            _movementDisableHeld = false;
            throw;
        }
#pragma warning restore CA1031
    }

    private void Disable(
        bool isMainMenu,
        bool preserveCollisionPatch = false,
        bool allowCameraChange = false)
    {
        var camera = _gameCamera;
        var lobbyCamera = _lobbyCamera;
        var errors = new List<Exception>();

        TryCleanup(() => _game.SetInputBlockersEnabled(false), errors);
        if (!isMainMenu)
            TryCleanup(ReleaseMovementLock, errors);

        TryCleanup(
            () => _presetManager.RestorePresetState(_previousActivePreset, _previousPresetOverride),
            errors);

        var cameraIsCurrent = camera is not null && IsActiveCameraCurrent();
        if (!cameraIsCurrent && !allowCameraChange && camera is not null)
        {
            errors.Add(new InvalidOperationException(
                "The Free Cam camera changed before cleanup; the stale camera was not dereferenced."));
        }

        if (cameraIsCurrent && camera is not null)
        {
            TryCleanup(() =>
            {
                camera->CurrentZoom = _previousZoom;
                camera->InterpolatedZoom = _previousZoom;
                camera->CurrentFoV = _previousFoV;
                camera->MinZoom = _previousMinZoom;
                camera->MaxZoom = _previousMaxZoom;
                camera->MinFoV = _previousMinFoV;
                camera->MaxFoV = _previousMaxFoV;
                camera->MinVRotation = _previousMinVRotation;
                camera->MaxVRotation = _previousMaxVRotation;
                camera->Tilt = _previousTilt;
                camera->LookAtHeightOffset = _previousLookAtHeightOffset;
                camera->Mode = _previousMode;
            }, errors);

            if (isMainMenu
                && lobbyCamera is not null
                && (nint)lobbyCamera == (nint)_game.LobbyCamera)
            {
                TryCleanup(() => lobbyCamera->LockPosition = _previousLockPosition, errors);
            }
        }

        TryCleanup(() => _game.RestoreFoVDelta(_previousFoVDelta), errors);
        if (!preserveCollisionPatch && !_game.ConflictActive)
        {
            // The configured value may have been changed while Free Cam was active. Restore
            // the current setting after the camera itself has been put back into its old state.
            TryCleanup(() => _game.SetCameraCollisionDisabled(_settings.EnableCameraNoClippy), errors);
        }
        TryCleanup(RestoreTitleAddons, errors);

        if (errors.Count > 0)
        {
            if (allowCameraChange && camera is not null && !cameraIsCurrent)
            {
                // The old camera is no longer valid. Free Cam must become inactive even when
                // another cleanup fails, or the camera hooks would keep using its old position.
                _gameCamera = null;
                _lobbyCamera = null;
                _cameraAddress = nint.Zero;
                _locked = false;
                _cleanupPending = true;
                _cleanupFailureLogged = false;
                _nextCleanupAttempt = 0;
            }

            // If the camera is still current, retain its identity for a restoration retry. The
            // movement flag is retained in both cases until ReleaseMovementLock succeeds.
            throw new AggregateException("One or more Cammy Free Cam disable operations failed.", errors);
        }

        _gameCamera = null;
        _lobbyCamera = null;
        _cameraAddress = nint.Zero;
        _locked = false;
        _movementDisableHeld = false;
        _cleanupPending = false;
        _cleanupFailureLogged = false;
        _nextCleanupAttempt = 0;
    }

    private void RetryInactiveCleanup()
    {
        var errors = ExecuteInactiveCleanup();
        if (errors.Count > 0)
        {
            MarkInactiveCleanupFailed(errors);
            throw new AggregateException("One or more inactive Free Cam cleanup operations failed.", errors);
        }

        CompleteInactiveCleanup();
    }

    /// <summary>
    /// Retries the remaining idempotent cleanup without throwing from the frame loop or the UI.
    /// </summary>
    /// <returns>True when no inactive cleanup is pending anymore.</returns>
    private bool TryRecoverInactiveCleanup()
    {
        if (!_cleanupPending)
            return true;

        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (now < _nextCleanupAttempt)
            return false;

        var errors = ExecuteInactiveCleanup();
        if (errors.Count > 0)
        {
            _nextCleanupAttempt = now + (System.Diagnostics.Stopwatch.Frequency * 2);
            MarkInactiveCleanupFailed(errors);
            return false;
        }

        CompleteInactiveCleanup();
        return true;
    }

    private List<Exception> ExecuteInactiveCleanup()
    {
        var errors = new List<Exception>();
        TryCleanup(() => _game.SetInputBlockersEnabled(false), errors);
        TryCleanup(ReleaseMovementLock, errors);
        TryCleanup(RestoreTitleAddons, errors);
        return errors;
    }

    private void MarkInactiveCleanupFailed(List<Exception> errors)
    {
        _cleanupPending = true;
        if (_cleanupFailureLogged)
            return;

        _cleanupFailureLogged = true;
        _context.PluginLog.Error(
            new AggregateException("One or more inactive Free Cam cleanup operations failed.", errors),
            "Cammy Free Cam could not finish its inactive cleanup. It will be retried automatically.");
    }

    private void CompleteInactiveCleanup()
    {
        _cleanupPending = false;
        _nextCleanupAttempt = 0;
        if (!_cleanupFailureLogged)
            return;

        _cleanupFailureLogged = false;
        _context.PluginLog.Information(
            "Cammy Free Cam completed its pending cleanup after a previous failure.");
    }

    private bool IsActiveCameraCurrent()
    {
        if (_gameCamera is null || _cameraAddress == nint.Zero)
            return false;

        var expected = _activeIsMainMenu ? (nint)_game.MenuCamera : (nint)_game.WorldCamera;
        return expected == _cameraAddress && (nint)_gameCamera == _cameraAddress;
    }

    private void CheckDeath()
    {
        var dead = _context.Condition[ConditionFlag.Unconscious];
        if (_onDeathActivated)
        {
            _onDeathActivated = dead;
            if (!_onDeathActivated && _onDeath && Enabled)
                Toggle(true);
            return;
        }

        if (!dead)
            return;

        if (!Enabled)
            Toggle(true);
        _onDeathActivated = true;
    }

    private void AcquireMovementLock()
    {
        if (_movementDisableHeld)
            return;

        _game.ForceDisableMovement++;
        _movementDisableHeld = true;
    }

    private void ReleaseMovementLock()
    {
        if (!_movementDisableHeld)
            return;

        if (_game.ForceDisableMovement > 0)
            _game.ForceDisableMovement--;
        _movementDisableHeld = false;
    }

    private void ShowControlsNotification()
    {
        _context.NotificationManager.AddNotification(new Notification
        {
            Type = NotificationType.Info,
            Title = "Cammy Free Cam",
            Content = ControlsString,
            InitialDuration = TimeSpan.FromSeconds(10),
        });
    }

    private void HideTitleAddons()
    {
        _titleAddonVisibility.Clear();
        foreach (var name in TitleAddons)
        {
            var addon = _context.GameGui.GetAddonByName<AtkUnitBase>(name, 1);
            if (addon is null)
                continue;

            _titleAddonVisibility[name] = addon->IsVisible;
            addon->IsVisible = false;
        }
    }

    private void RestoreTitleAddons()
    {
        foreach (var (name, visible) in _titleAddonVisibility)
        {
            var addon = _context.GameGui.GetAddonByName<AtkUnitBase>(name, 1);
            if (addon is not null)
                addon->IsVisible = visible;
        }

        _titleAddonVisibility.Clear();
    }

    private static void TryCleanup(Action cleanup, List<Exception> errors)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        ArgumentNullException.ThrowIfNull(errors);

#pragma warning disable CA1031 // Every cleanup operation must run, even if an earlier one fails.
        try
        {
            cleanup();
        }
        catch (Exception ex)
        {
            errors.Add(ex);
        }
#pragma warning restore CA1031
    }

    private enum FreeCamBindings
    {
        Forward,
        Backward,
        Left,
        Left2,
        Right,
        Right2,
        Ascend,
        Ascend2,
        Descend,
        ToggleLock,
        EndFreeCam,
        ControllerAscend,
        ControllerDescend,
        ControllerToggleLock,
        ControllerAdjustSpeedModifier,
        ControllerEndFreeCam,
    }
}

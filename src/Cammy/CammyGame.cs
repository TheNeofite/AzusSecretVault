using AzusSecretVault.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace AzusSecretVault.Cammy;

/// <summary>
/// Owns Cammy's game hooks, camera patch and native camera access.
/// </summary>
/// <remarks>
/// This is the module-safe adaptation of Cammy v2.1.1.2's Game class and the subset of
/// UnknownX7/Hypostasis used by Cammy. Every hook and patch is owned by one module instance.
/// </remarks>
internal sealed unsafe class CammyGame
{
    private const string CameraCollisionSignature =
        "E8 ?? ?? ?? ?? 84 C0 0F 84 ?? ?? ?? ?? F3 0F 10 44 24 ?? 41 B7 01";

    private static readonly byte[] CameraCollisionPatchBytes = [0x30, 0xC0, 0x90, 0x90, 0x90];

    private readonly ModuleContext _context;
    private readonly ISigScanner _scanner;
    private readonly IGameInteropProvider _gameInteropProvider;

    private Hook<SetCameraLookAtDelegate>? _setCameraLookAtHook;
    private Hook<GetCameraPositionDelegate>? _getCameraPositionHook;
    private Hook<GetCameraTargetDelegate>? _getCameraTargetHook;
    private Hook<CanChangePerspectiveDelegate>? _canChangePerspectiveHook;
    private Hook<GetZoomDeltaDelegate>? _getZoomDeltaHook;
    private Hook<GetCameraAutoRotateModeDelegate>? _getCameraAutoRotateModeHook;
    private Hook<GetCameraMaxMaintainDistanceDelegate>? _getCameraMaxMaintainDistanceHook;
    private Hook<UpdateLookAtHeightOffsetDelegate>? _updateLookAtHeightOffsetHook;
    private Hook<ShouldDisplayObjectDelegate>? _shouldDisplayObjectHook;

    private Hook<InputIdDelegate>? _isInputIdHeldHook;
    private Hook<InputIdDelegate>? _isInputIdPressedHook;
    private Hook<InputIdDelegate>? _isInputIdLongPressedHook;
    private Hook<InputIdDelegate>? _isInputIdReleasedHook;
    private Hook<GetAxisInputDelegate>? _getAxisInputHook;
    private Hook<CancelEmoteDelegate>? _cancelEmoteHook;

    private GetWorldBonePositionDelegate? _getWorldBonePosition;
    private GetMouseWheelStatusDelegate? _getMouseWheelStatus;
    private nint _fovDeltaAddress;
    private nint _forceDisableMovementAddress;
    private float? _originalFovDelta;
    private float? _lastWrittenFovDelta;
    private CammyGameCamera* _worldCamera;
    private CammyGameCamera* _menuCamera;
    private CammyLobbyCamera* _lobbyCamera;
    private CammyInputData* _inputData;
    private GameObject* _previousCameraTarget;
    private Vector3 _previousCameraTargetPosition;
    private float _cachedDefaultLookAtHeightOffset;
    private float _interpolatedHeight;
    private bool _disposed;
    private bool _conflictActive;

    public CammyGame(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _scanner = context.SigScanner;
        _gameInteropProvider = context.GameInteropProvider;
    }

    public CammyPresetManager? PresetManager { internal get; set; }
    public CammyFreeCam? FreeCam { internal get; set; }
    public bool EnableSpectating { get; set; }
    public bool IsSpectating { get; private set; }
    public bool IsCameraCollisionPatchAvailable => CameraNoClippyPatch is not null;
    public bool IsCameraCollisionPatchEnabled => CameraNoClippyPatch?.IsEnabled == true;
    public bool ConflictActive
    {
        get => _conflictActive;
        set => _conflictActive = value;
    }

    public CammyGameCamera* WorldCamera => _worldCamera;
    public CammyGameCamera* MenuCamera => _menuCamera;
    public CammyLobbyCamera* LobbyCamera => _lobbyCamera;

    public CammyAsmPatch? CameraNoClippyPatch { get; private set; }

    public float FoVDelta
    {
        get => _fovDeltaAddress == nint.Zero ? 0f : *(float*)_fovDeltaAddress;
        set
        {
            if (_fovDeltaAddress == nint.Zero)
                return;

            *(float*)_fovDeltaAddress = value;
            _lastWrittenFovDelta = value;
        }
    }

    /// <summary>
    /// Restores a vault-owned FoV delta only while the native value still matches the last
    /// value written by this instance. A conflicting plugin's value must not be overwritten.
    /// </summary>
    public void RestoreFoVDelta(float value)
    {
        if (!ShouldRestoreFoVDelta(_conflictActive, _lastWrittenFovDelta, FoVDelta))
            return;

        FoVDelta = value;
    }

    internal static bool ShouldRestoreFoVDelta(
        bool conflictActive,
        float? lastWrittenFovDelta,
        float currentFovDelta)
        => !conflictActive
            && lastWrittenFovDelta is { } lastWritten
            && currentFovDelta == lastWritten;

    public void RestoreOriginalFoVDelta()
    {
        if (_originalFovDelta is { } original)
            RestoreFoVDelta(original);
    }

    public ref int ForceDisableMovement
        => ref *(int*)_forceDisableMovementAddress;

    public void Initialize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var cameraManager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager.Instance();
        if (cameraManager is null)
            throw new InvalidOperationException("The game camera manager is not available yet.");

        _worldCamera = (CammyGameCamera*)cameraManager->Camera;
        _menuCamera = (CammyGameCamera*)cameraManager->LobbyCamera;
        _lobbyCamera = (CammyLobbyCamera*)cameraManager->LobbyCamera;
        if (_worldCamera is null || _worldCamera->VTable is null)
            throw new InvalidOperationException("Cammy's world camera or camera vtable could not be validated.");

        var framework = Framework.Instance();
        if (framework is null || framework->UIModule is null)
            throw new InvalidOperationException("Cammy's input data could not be validated.");

        _inputData = (CammyInputData*)framework->UIModule->GetUIInputData();
        if (_inputData is null)
            throw new InvalidOperationException("Cammy's input data pointer is unavailable.");

        _fovDeltaAddress = GetStaticAddress(
            "F3 0F 59 35 ?? ?? ?? ?? F3 0F 10 45 ??",
            0,
            "the camera FoV delta");
        _forceDisableMovementAddress = GetStaticAddress(
            "F3 0F 10 05 ?? ?? ?? ?? 0F 2E C7",
            4,
            "the movement-disable counter");
        _originalFovDelta = *(float*)_fovDeltaAddress;

        var worldBonePositionAddress = ScanText(
            "E8 ?? ?? ?? ?? 84 C0 74 61 F3 0F 10 44 24",
            "the world bone position function");
        _getWorldBonePosition = Marshal.GetDelegateForFunctionPointer<GetWorldBonePositionDelegate>(
            worldBonePositionAddress);

        CreateCameraHooks();
        CreateInputHooks();
        CreateCameraCollisionPatch();
    }

    public (bool WorldCameraChanged, bool MenuCameraChanged) RefreshNativePointers()
    {
        if (_disposed)
            return (false, false);

        var oldWorldCamera = (nint)_worldCamera;
        var oldMenuCamera = (nint)_menuCamera;
        var cameraManager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager.Instance();
        if (cameraManager is not null)
        {
            var worldCamera = (CammyGameCamera*)cameraManager->Camera;
            _worldCamera = worldCamera != null && worldCamera->VTable != null ? worldCamera : null;

            var menuCamera = (CammyGameCamera*)cameraManager->LobbyCamera;
            _menuCamera = menuCamera != null ? menuCamera : null;
            _lobbyCamera = menuCamera != null ? (CammyLobbyCamera*)menuCamera : null;
        }
        else
        {
            _worldCamera = null;
            _menuCamera = null;
            _lobbyCamera = null;
        }

        var framework = Framework.Instance();
        if (framework is not null && framework->UIModule is not null)
        {
            var inputData = (CammyInputData*)framework->UIModule->GetUIInputData();
            _inputData = inputData;
        }
        else
        {
            _inputData = null;
        }

        return (
            oldWorldCamera != (nint)_worldCamera,
            oldMenuCamera != (nint)_menuCamera);
    }

    /// <summary>
    /// Restores the collision patch to the byte baseline captured by this instance. This is
    /// used after the conflicting original plugin has been unloaded.
    /// </summary>
    public void RestoreCollisionPatchBaseline()
    {
        if (CameraNoClippyPatch is not null)
        {
            CameraNoClippyPatch.RestoreOriginalBytes();
            return;
        }

        // A partially initialized runtime may no longer own an in-memory patch object. Use the
        // durable baseline instead of treating a null conditional as a successful restore.
        if (!CammyPatchRecovery.TryRestore(
                _context.Configuration,
                _context.SaveSettings,
                out var recoveryError))
        {
            throw new InvalidOperationException(recoveryError);
        }
    }

    /// <summary>
    /// Transfers ownership of an installed collision patch to a conflicting original plugin.
    /// The baseline is restored only after that plugin has unloaded.
    /// </summary>
    public void RelinquishCollisionPatch()
    {
        var patch = CameraNoClippyPatch;
        if (patch is null || !patch.IsEnabled)
            return;

        // Persist the old-byte baseline before ownership changes. If persistence fails, the
        // patch remains owned by this instance and can still be restored during cleanup.
        var recoveryState = patch.CreateRecoveryState();
        CammyPatchRecovery.Persist(
            _context.Configuration,
            recoveryState,
            _context.SaveSettings);
        patch.Relinquish();
    }

    /// <summary>
    /// Resumes the vault implementation after an original-plugin conflict. If any part of the
    /// recovery fails, all camera hooks are suspended again so the two implementations cannot
    /// remain partially active at the same time.
    /// </summary>
    public void ResumeFromConflict(bool disableCollision)
    {
        var errors = new List<Exception>();
        TryCleanup(Resume, errors);
        TryCleanup(RestoreCollisionPatchBaseline, errors);
        TryCleanup(() => SetCameraCollisionDisabled(disableCollision), errors);

        if (errors.Count == 0)
            return;

        TryCleanup(Suspend, errors);
        throw new AggregateException("Cammy could not be resumed consistently after the plugin conflict.", errors);
    }

    public void SetCameraCollisionDisabled(bool disabled)
    {
        if (CameraNoClippyPatch is null)
            return;

        if (disabled)
            CameraNoClippyPatch.Enable();
        else
            CameraNoClippyPatch.Disable();
    }

    public void SetInputBlockersEnabled(bool enabled)
    {
        var enableOperations = new List<Action>
        {
            () => SetHookEnabled(_isInputIdHeldHook, true),
            () => SetHookEnabled(_isInputIdPressedHook, true),
            () => SetHookEnabled(_isInputIdLongPressedHook, true),
            () => SetHookEnabled(_isInputIdReleasedHook, true),
            () => SetHookEnabled(_getAxisInputHook, true),
            () => SetHookEnabled(_cancelEmoteHook, true),
        };
        var disableOperations = new List<Action>
        {
            () => SetHookEnabled(_isInputIdHeldHook, false),
            () => SetHookEnabled(_isInputIdPressedHook, false),
            () => SetHookEnabled(_isInputIdLongPressedHook, false),
            () => SetHookEnabled(_isInputIdReleasedHook, false),
            () => SetHookEnabled(_getAxisInputHook, false),
            () => SetHookEnabled(_cancelEmoteHook, false),
        };

        var errors = ExecuteHookOperations(enabled ? enableOperations : disableOperations);
        if (errors.Count == 0)
            return;

        // A failed enable is rolled back. A failed disable is retried once so a partially
        // blocked input state cannot survive a conflict suspension unnoticed.
        errors.AddRange(ExecuteHookOperations(disableOperations));
        throw new AggregateException("One or more Cammy input blocker operations failed.", errors);
    }

    public bool IsInputIdHeld(uint inputId)
        => _inputData is not null && (_isInputIdHeldHook?.Original(_inputData, inputId) ?? false);

    public bool IsInputIdPressed(uint inputId)
        => _inputData is not null && (_isInputIdPressedHook?.Original(_inputData, inputId) ?? false);

    public bool IsInputIdReleased(uint inputId)
        => _inputData is not null && (_isInputIdReleasedHook?.Original(_inputData, inputId) ?? false);

    public int GetAxisInput(uint inputId)
        => _inputData is null ? 0 : (_getAxisInputHook?.Original(_inputData, inputId) ?? 0);

    public sbyte GetMouseWheelStatus() => _getMouseWheelStatus?.Invoke() ?? 0;

    public float? GetDefaultLookAtHeightOffset()
    {
        if (_worldCamera is null)
            return null;

        var objectManager = GameObjectManager.Instance();
        if (objectManager is null)
            return null;

        var sortedObjects = objectManager->Objects.IndexSorted;
        if (sortedObjects.Length == 0)
            return 0f;

        var gameObject = sortedObjects[0].Value;
        if (gameObject is null)
            return 0f;

        var previous = _worldCamera->LookAtHeightOffset;
        if (!_updateLookAtHeightOffsetHook!.Original(_worldCamera, gameObject, false))
            return null;

        var result = _worldCamera->LookAtHeightOffset;
        _worldCamera->LookAtHeightOffset = previous;
        return result;
    }

    public Vector3 GetBoneWorldPosition(GameObject* gameObject, uint bone)
    {
        var result = Vector3.Zero;
        _getWorldBonePosition?.Invoke(gameObject, bone, &result);
        return result;
    }

    public void Suspend()
    {
        if (_disposed)
            return;

        var errors = new List<Exception>();
        TryCleanup(() => SetInputBlockersEnabled(false), errors);
        TryCleanup(() => SetCameraHooksEnabled(false), errors);

        if (errors.Count > 0)
            throw new AggregateException("One or more Cammy hook suspension operations failed.", errors);
    }

    public void Resume()
    {
        if (_disposed)
            return;

        var errors = ExecuteHookOperations(GetCameraHookOperations(enabled: true));
        if (errors.Count == 0)
            return;

        // Roll back a partial resume so no mixture of enabled and disabled hooks remains.
        errors.AddRange(ExecuteHookOperations(GetCameraHookOperations(enabled: false)));
        throw new AggregateException("Cammy hooks could not be resumed consistently.", errors);
    }

#pragma warning disable CA1065 // Cleanup failures must remain visible to ModuleManager.
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        var errors = new List<Exception>();

        TryCleanup(() => SetInputBlockersEnabled(false), errors);
        TryCleanup(() => SetHookEnabled(_setCameraLookAtHook, false), errors);
        TryCleanup(() => SetHookEnabled(_getCameraPositionHook, false), errors);
        TryCleanup(() => SetHookEnabled(_getCameraTargetHook, false), errors);
        TryCleanup(() => SetHookEnabled(_canChangePerspectiveHook, false), errors);
        TryCleanup(() => SetHookEnabled(_getZoomDeltaHook, false), errors);
        TryCleanup(() => SetHookEnabled(_getCameraAutoRotateModeHook, false), errors);
        TryCleanup(() => SetHookEnabled(_getCameraMaxMaintainDistanceHook, false), errors);
        TryCleanup(() => SetHookEnabled(_updateLookAtHeightOffsetHook, false), errors);
        TryCleanup(() => SetHookEnabled(_shouldDisplayObjectHook, false), errors);
        TryCleanup(() => CameraNoClippyPatch?.Disable(), errors);
        TryCleanup(RestoreOriginalFoVDelta, errors);
        TryCleanup(() => CameraNoClippyPatch?.Dispose(), errors);

        if (errors.Count > 0)
            throw new AggregateException("One or more Cammy runtime cleanup operations failed.", errors);
    }
#pragma warning restore CA1065

    private void CreateCameraHooks()
    {
        var vtable = _worldCamera->VTable;
        _setCameraLookAtHook = CreateHook<SetCameraLookAtDelegate>(vtable[15], SetCameraLookAtDetour, enable: true);
        _getCameraPositionHook = CreateHook<GetCameraPositionDelegate>(vtable[16], GetCameraPositionDetour, enable: true);
        _getCameraTargetHook = CreateHook<GetCameraTargetDelegate>(vtable[18], GetCameraTargetDetour, enable: true);
        _canChangePerspectiveHook = CreateHook<CanChangePerspectiveDelegate>(vtable[23], CanChangePerspectiveDetour, enable: true);
        _getZoomDeltaHook = CreateHook<GetZoomDeltaDelegate>(vtable[29], GetZoomDeltaDetour, enable: true);

        var autoRotateAddress = ScanText(
            "E8 ?? ?? ?? ?? 48 8B CB 85 C0 0F 84 ?? ?? ?? ?? 83 E8 01",
            "the camera auto-rotate function");
        _getCameraAutoRotateModeHook = CreateHook<GetCameraAutoRotateModeDelegate>(
            autoRotateAddress,
            GetCameraAutoRotateModeDetour,
            enable: true);

        var maintainDistanceAddress = ScanText(
            "E8 ?? ?? ?? ?? F3 0F 5D 44 24 58",
            "the camera maintain-distance function");
        _getCameraMaxMaintainDistanceHook = CreateHook<GetCameraMaxMaintainDistanceDelegate>(
            maintainDistanceAddress,
            GetCameraMaxMaintainDistanceDetour,
            enable: true);

        var updateLookAtAddress = ScanText(
            "48 89 5C 24 ?? 48 89 74 24 ?? 57 48 83 EC 40 48 8B 02 48 8B F1 48 8B CA",
            "the camera look-at-height function");
        _updateLookAtHeightOffsetHook = CreateHook<UpdateLookAtHeightOffsetDelegate>(
            updateLookAtAddress,
            UpdateLookAtHeightOffsetDetour,
            enable: true);

        var shouldDisplayAddress = ScanText(
            "E8 ?? ?? ?? ?? 84 C0 75 18 48 8D 0D ?? ?? ?? ?? B3 01",
            "the camera object-visibility function");
        _shouldDisplayObjectHook = CreateHook<ShouldDisplayObjectDelegate>(
            shouldDisplayAddress,
            ShouldDisplayObjectDetour,
            enable: true);
    }

    private void CreateInputHooks()
    {
        _isInputIdHeldHook = CreateHook<InputIdDelegate>(
            ScanText("E9 ?? ?? ?? ?? B9 4F 01 00 00", "the held-input function"),
            IsInputIdHeldDetour,
            enable: false);
        _isInputIdPressedHook = CreateHook<InputIdDelegate>(
            ScanText("E9 ?? ?? ?? ?? 83 7F 44 02", "the pressed-input function"),
            IsInputIdPressedDetour,
            enable: false);
        _isInputIdLongPressedHook = CreateHook<InputIdDelegate>(
            ScanText("E8 ?? ?? ?? ?? 84 C0 74 37 EB 06", "the long-pressed-input function"),
            IsInputIdLongPressedDetour,
            enable: false);
        _isInputIdReleasedHook = CreateHook<InputIdDelegate>(
            ScanText("E8 ?? ?? ?? ?? 88 43 0F", "the released-input function"),
            IsInputIdReleasedDetour,
            enable: false);
        _getAxisInputHook = CreateHook<GetAxisInputDelegate>(
            ScanText("E8 ?? ?? ?? ?? 66 44 0F 6E C3", "the analog-input function"),
            GetAxisInputDetour,
            enable: false);
        var mouseWheelAddress = ScanText(
            "E8 ?? ?? ?? ?? F7 D8 48 8B CB",
            "the mouse-wheel function");
        _getMouseWheelStatus = Marshal.GetDelegateForFunctionPointer<GetMouseWheelStatusDelegate>(
            mouseWheelAddress);
        _cancelEmoteHook = CreateHook<CancelEmoteDelegate>(
            ScanText("E8 ?? ?? ?? ?? 48 8B 7B 08 45 33 C0", "the cancel-emote function"),
            CancelEmoteDetour,
            enable: false);
    }

    private void CreateCameraCollisionPatch()
    {
        if (!_scanner.TryScanModule(CameraCollisionSignature, out var address) || address == nint.Zero)
            return;

        var patch = new CammyAsmPatch(address, CameraCollisionPatchBytes);
        CameraNoClippyPatch = patch;
    }

    private Hook<T> CreateHook<T>(nint address, T detour, bool enable)
        where T : Delegate
    {
        if (address == nint.Zero)
            throw new InvalidOperationException("A required Cammy hook address was invalid.");

        var hook = _gameInteropProvider.HookFromAddress(
            address,
            detour,
            IGameInteropProvider.HookBackend.Automatic);
        _context.Track(hook);

        if (enable)
            hook.Enable();
        else if (hook.IsEnabled)
            hook.Disable();

        return hook;
    }

    private nint ScanText(string signature, string description)
    {
        if (!_scanner.TryScanText(signature, out var address) || address == nint.Zero)
            throw new InvalidOperationException($"Could not find {description} signature.");

        return address;
    }

    private nint GetStaticAddress(string signature, int fieldOffset, string description)
    {
        // Dalamud resolves the RIP-relative static base at the matched instruction. The optional
        // offset is the field offset inside that static and must be added exactly once.
        if (!_scanner.TryGetStaticAddressFromSig(signature, out var address) || address == nint.Zero)
            throw new InvalidOperationException($"Could not find {description} signature.");

        return address + fieldOffset;
    }

    private void SetCameraHooksEnabled(bool enabled)
    {
        var errors = ExecuteHookOperations(GetCameraHookOperations(enabled));
        if (errors.Count == 0)
            return;

        // A failed enable is rolled back. A failed disable is retried once so a partial hook
        // state is not accepted as a successful conflict suspension.
        errors.AddRange(ExecuteHookOperations(GetCameraHookOperations(enabled: false)));
        throw new AggregateException("One or more Cammy camera hook operations failed.", errors);
    }

    private List<Action> GetCameraHookOperations(bool enabled)
        =>
        [
            () => SetHookEnabled(_setCameraLookAtHook, enabled),
            () => SetHookEnabled(_getCameraPositionHook, enabled),
            () => SetHookEnabled(_getCameraTargetHook, enabled),
            () => SetHookEnabled(_canChangePerspectiveHook, enabled),
            () => SetHookEnabled(_getZoomDeltaHook, enabled),
            () => SetHookEnabled(_getCameraAutoRotateModeHook, enabled),
            () => SetHookEnabled(_getCameraMaxMaintainDistanceHook, enabled),
            () => SetHookEnabled(_updateLookAtHeightOffsetHook, enabled),
            () => SetHookEnabled(_shouldDisplayObjectHook, enabled),
        ];

    private static List<Exception> ExecuteHookOperations(IEnumerable<Action> operations)
    {
        var errors = new List<Exception>();
        foreach (var operation in operations)
        {
#pragma warning disable CA1031 // Every hook operation must run, even if an earlier one fails.
            try
            {
                operation();
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
#pragma warning restore CA1031
        }

        return errors;
    }

    private static void SetHookEnabled<T>(Hook<T>? hook, bool enabled)
        where T : Delegate
    {
        if (hook is null || hook.IsDisposed)
            return;

        if (enabled)
        {
            if (!hook.IsEnabled)
                hook.Enable();
        }
        else if (hook.IsEnabled)
        {
            hook.Disable();
        }
    }

    private void SetCameraLookAtDetour(
        CammyGameCamera* camera,
        Vector3* lookAtPosition,
        Vector3* cameraPosition,
        Vector3* additional)
    {
        if (FreeCam?.Enabled == true)
            return;

        _setCameraLookAtHook!.Original(camera, lookAtPosition, cameraPosition, additional);
    }

    private void GetCameraPositionDetour(
        CammyGameCamera* camera,
        GameObject* target,
        Vector3* position,
        CammyBool swapPerson)
    {
        if (FreeCam?.Enabled == true)
        {
            *position = FreeCam.Position;
            return;
        }

        _getCameraPositionHook!.Original(camera, target, position, swapPerson);
        if (target is null || PresetManager is null)
            return;

        var preset = PresetManager.CurrentPreset;
        var firstPerson = preset.ViewBobMode == CammyViewBobSetting.FirstPerson
            && (camera->Mode == 0 || (camera->Transition != 0f && camera->ControlType <= 2));
        var outOfCombat = preset.ViewBobMode == CammyViewBobSetting.OutOfCombat
            && !_context.Condition[ConditionFlag.InCombat];
        var always = preset.ViewBobMode == CammyViewBobSetting.Always;

        if ((firstPerson || outOfCombat || always) && target->DrawObject is not null)
        {
            if (target != _previousCameraTarget)
                _previousCameraTargetPosition = target->Position;

            var newPosition = GetBoneWorldPosition(target, 26)
                + ((Vector3)target->Position - _previousCameraTargetPosition);
            var distance = target->Position.Y - _interpolatedHeight;
            if (target == _previousCameraTarget && distance is > -3f and < 3f)
            {
                var amount = distance * (float)_context.UpdateDelta.TotalSeconds * 10f;
                _interpolatedHeight = distance >= 0
                    ? MathF.Max(
                        _interpolatedHeight + MathF.Min(MathF.Max(amount, 0f), distance),
                        target->Position.Y - 0.7f)
                    : MathF.Min(
                        _interpolatedHeight + MathF.Max(MathF.Min(amount, 0f), distance),
                        target->Position.Y + 0.7f);
            }
            else
            {
                _interpolatedHeight = target->Position.Y;
            }

            position->X = newPosition.X;
            position->Y = newPosition.Y - (target->Position.Y - _interpolatedHeight);
            position->Z = newPosition.Z;
            _previousCameraTarget = target;
            _previousCameraTargetPosition = target->Position;
        }
        else
        {
            if (preset.ViewBobMode != CammyViewBobSetting.Disabled
                && _context.IsInFrameworkUpdateThread
                && (nint)target == _context.ObjectTable.LocalPlayer?.Address)
            {
                var defaultOffset = GetDefaultLookAtHeightOffset();
                if (defaultOffset.HasValue)
                    _cachedDefaultLookAtHeightOffset = defaultOffset.Value;

                position->Y += _cachedDefaultLookAtHeightOffset;
            }

            _previousCameraTarget = null;
        }

        position->Y += preset.HeightOffset;
        if (preset.SideOffset == 0f || camera->Mode != 1)
            return;

        const float halfPi = MathF.PI / 2f;
        var angle = _worldCamera->CurrentHRotation - halfPi;
        position->X += -preset.SideOffset * MathF.Sin(angle);
        position->Z += -preset.SideOffset * MathF.Cos(angle);
    }

    private GameObject* GetCameraTargetDetour(CammyGameCamera* camera)
    {
        if (EnableSpectating)
        {
            if (_context.TargetManager.FocusTarget is { } focusTarget)
            {
                IsSpectating = true;
                return (GameObject*)focusTarget.Address;
            }

            if (_context.TargetManager.SoftTarget is { } softTarget)
            {
                IsSpectating = true;
                return (GameObject*)softTarget.Address;
            }
        }

        if (PresetManager?.DeathCamMode == CammyDeathCamSetting.Spectate
            && _context.Condition[ConditionFlag.Unconscious]
            && _context.TargetManager.Target is { } target)
        {
            IsSpectating = true;
            return (GameObject*)target.Address;
        }

        IsSpectating = false;
        return _getCameraTargetHook!.Original(camera);
    }

    private CammyBool CanChangePerspectiveDetour() => FreeCam?.Enabled != true;

    private float GetZoomDeltaDetour() => PresetManager?.CurrentPreset.ZoomDelta ?? 0.75f;

    private byte GetCameraAutoRotateModeDetour(CammyGameCamera* camera, Framework* framework)
        => (byte)(FreeCam?.Enabled == true || IsSpectating
            ? 4
            : _getCameraAutoRotateModeHook!.Original(camera, framework));

    private float GetCameraMaxMaintainDistanceDetour(CammyGameCamera* camera)
    {
        var result = _getCameraMaxMaintainDistanceHook!.Original(camera);
        return result < 10f ? result : camera->MaxZoom;
    }

    private CammyBool UpdateLookAtHeightOffsetDetour(
        CammyGameCamera* camera,
        GameObject* gameObject,
        CammyBool zero)
    {
        var result = _updateLookAtHeightOffsetHook!.Original(camera, gameObject, zero);
        if (result
            && !zero
            && gameObject is not null
            // The original Cammy calls this while deserializing its configuration, which can
            // happen off the framework thread. ObjectTable.LocalPlayer throws there.
            && _context.IsInFrameworkUpdateThread
            && (nint)gameObject == _context.ObjectTable.LocalPlayer?.Address
            && PresetManager is not null
            && PresetManager.CurrentPreset != PresetManager.DefaultPreset)
        {
            camera->LookAtHeightOffset = PresetManager.CurrentPreset.LookAtHeightOffset;
        }

        return result;
    }

    private CammyBool ShouldDisplayObjectDetour(
        CammyGameCamera* camera,
        GameObject* gameObject,
        Vector3* cameraPosition,
        Vector3* cameraLookAt)
        => (!_context.IsInFrameworkUpdateThread
            || (nint)gameObject != _context.ObjectTable.LocalPlayer?.Address
            || camera != _worldCamera
            || camera->Mode != 0
            || (camera->Transition != 0f && camera->ControlType <= 2))
            && _shouldDisplayObjectHook!.Original(camera, gameObject, cameraPosition, cameraLookAt);

    private CammyBool IsInputIdHeldDetour(CammyInputData* inputData, uint inputId)
        => !CammyFreeCam.IsFreeCamInput(inputId) && _isInputIdHeldHook!.Original(inputData, inputId);

    private CammyBool IsInputIdPressedDetour(CammyInputData* inputData, uint inputId)
        => !CammyFreeCam.IsFreeCamInput(inputId) && _isInputIdPressedHook!.Original(inputData, inputId);

    private CammyBool IsInputIdLongPressedDetour(CammyInputData* inputData, uint inputId)
        => !CammyFreeCam.IsFreeCamInput(inputId) && _isInputIdLongPressedHook!.Original(inputData, inputId);

    private CammyBool IsInputIdReleasedDetour(CammyInputData* inputData, uint inputId)
        => !CammyFreeCam.IsFreeCamInput(inputId) && _isInputIdReleasedHook!.Original(inputData, inputId);

    private int GetAxisInputDetour(CammyInputData* inputData, uint inputId)
        => inputId is not (3 or 4) ? _getAxisInputHook!.Original(inputData, inputId) : 0;

    private CammyBool CancelEmoteDetour(CammyEmoteController* controller, nint unknown) => false;

    private delegate void SetCameraLookAtDelegate(
        CammyGameCamera* camera,
        Vector3* lookAtPosition,
        Vector3* cameraPosition,
        Vector3* additional);

    private delegate void GetCameraPositionDelegate(
        CammyGameCamera* camera,
        GameObject* target,
        Vector3* position,
        CammyBool swapPerson);

    private delegate GameObject* GetCameraTargetDelegate(CammyGameCamera* camera);

    private delegate CammyBool CanChangePerspectiveDelegate();

    private delegate float GetZoomDeltaDelegate();

    private delegate byte GetCameraAutoRotateModeDelegate(CammyGameCamera* camera, Framework* framework);

    private delegate float GetCameraMaxMaintainDistanceDelegate(CammyGameCamera* camera);

    private delegate CammyBool UpdateLookAtHeightOffsetDelegate(
        CammyGameCamera* camera,
        GameObject* gameObject,
        CammyBool zero);

    private delegate CammyBool ShouldDisplayObjectDelegate(
        CammyGameCamera* camera,
        GameObject* gameObject,
        Vector3* cameraPosition,
        Vector3* cameraLookAt);

    private delegate CammyBool InputIdDelegate(CammyInputData* inputData, uint inputId);

    private delegate int GetAxisInputDelegate(CammyInputData* inputData, uint inputId);

    private delegate sbyte GetMouseWheelStatusDelegate();

    private delegate CammyBool CancelEmoteDelegate(CammyEmoteController* controller, nint unknown);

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

    private delegate CammyBool GetWorldBonePositionDelegate(
        GameObject* gameObject,
        uint bone,
        Vector3* outputPosition);
}

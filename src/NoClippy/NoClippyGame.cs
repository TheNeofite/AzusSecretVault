using AzusSecretVault.Core;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Application.Network;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Network;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace AzusSecretVault.NoClippy;

/// <summary>The ActionManager fields used by NoClippy, overlaid on the native instance.</summary>
[StructLayout(LayoutKind.Explicit)]
internal struct ActionManagerLayout
{
    [FieldOffset(0x8)] public float AnimationLock;
    [FieldOffset(0x28)] public bool IsCasting;
    [FieldOffset(0x30)] public float ElapsedCastTime;
    [FieldOffset(0x34)] public float CastTime;
    [FieldOffset(0x60)] public float RemainingComboTime;
    [FieldOffset(0x68)] public bool IsQueued;
    [FieldOffset(0x120)] public ushort CurrentSequence;
    [FieldOffset(0x5FC)] public bool IsGcdRecastActive;
    [FieldOffset(0x600)] public uint CurrentGcdAction;
    [FieldOffset(0x604)] public float ElapsedGcdRecastTime;
    [FieldOffset(0x608)] public float GcdRecastTime;
}

/// <summary>
/// Native hooks used by the NoClippy port: action use, cast begin/interrupt, action effect
/// receive and outgoing packets. Instance-owned instead of static plugin state.
/// </summary>
internal sealed unsafe class NoClippyGame : IDisposable
{
    public const float DefaultClientAnimationLock = 0.5f;

    private readonly ModuleContext _context;
    private readonly Hook<UseActionLocationDelegate> _useActionLocationHook;
    private readonly Hook<CastBeginDelegate> _castBeginHook;
    private readonly Hook<CastInterruptDelegate> _castInterruptHook;
    private readonly Hook<ActionEffectHandler.Delegates.Receive> _receiveActionEffectHook;
    private readonly Hook<ZoneClient.Delegates.SendPacket> _sendPacketHook;
    private bool _invokeCastInterrupt;
    private bool _disposed;

    private delegate byte UseActionLocationDelegate(
        nint actionManager,
        uint actionType,
        uint actionId,
        ulong targetedActorId,
        nint vectorLocation,
        uint param,
        byte c);

    private delegate void CastBeginDelegate(uint entityId, ActorCastPacket* packet);

    private delegate void CastInterruptDelegate(nint actionManager);

    public NoClippyGame(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        var manager = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();
        if (manager == null)
            throw new InvalidOperationException("The ActionManager is unavailable.");
        ActionManager = (ActionManagerLayout*)manager;

        Hook<UseActionLocationDelegate>? useActionLocation = null;
        Hook<CastBeginDelegate>? castBegin = null;
        Hook<CastInterruptDelegate>? castInterrupt = null;
        Hook<ActionEffectHandler.Delegates.Receive>? receiveActionEffect = null;
        Hook<ZoneClient.Delegates.SendPacket>? sendPacket = null;
        try
        {
            useActionLocation = context.GameInteropProvider.HookFromAddress<UseActionLocationDelegate>(
                (nint)FFXIVClientStructs.FFXIV.Client.Game.ActionManager.MemberFunctionPointers.UseActionLocation,
                UseActionLocationDetour);
            castBegin = context.GameInteropProvider.HookFromAddress<CastBeginDelegate>(
                context.SigScanner.ScanText("40 53 57 48 81 EC ?? ?? ?? ?? 48 8B FA 8B D1"),
                CastBeginDetour);
            castInterrupt = context.GameInteropProvider.HookFromAddress<CastInterruptDelegate>(
                context.SigScanner.ScanText("48 8B C4 48 83 EC 48 48 89 58 08"),
                CastInterruptDetour);
            receiveActionEffect = context.GameInteropProvider.HookFromAddress<ActionEffectHandler.Delegates.Receive>(
                ActionEffectHandler.Addresses.Receive.Value,
                ReceiveActionEffectDetour);
            sendPacket = context.GameInteropProvider.HookFromAddress<ZoneClient.Delegates.SendPacket>(
                (nint)ZoneClient.MemberFunctionPointers.SendPacket,
                SendPacketDetour);

            useActionLocation.Enable();
            castBegin.Enable();
            castInterrupt.Enable();
            receiveActionEffect.Enable();
            sendPacket.Enable();
        }
        catch
        {
            useActionLocation?.Dispose();
            castBegin?.Dispose();
            castInterrupt?.Dispose();
            receiveActionEffect?.Dispose();
            sendPacket?.Dispose();
            throw;
        }

        _useActionLocationHook = useActionLocation!;
        _castBeginHook = castBegin!;
        _castInterruptHook = castInterrupt!;
        _receiveActionEffectHook = receiveActionEffect!;
        _sendPacketHook = sendPacket!;
    }

    public delegate void UseActionLocationEventDelegate(
        nint actionManager,
        uint actionType,
        uint actionId,
        ulong targetedActorId,
        nint vectorLocation,
        uint param,
        byte ret);

    public delegate void CastBeginEventDelegate(uint entityId);

    public delegate void CastInterruptEventDelegate(nint actionManager);

    public delegate void ReceiveActionEffectEventDelegate(
        uint casterEntityId,
        Character* casterPtr,
        Vector3* targetPos,
        ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects,
        GameObjectId* targetEntityIds,
        float oldLock,
        float newLock);

    public event UseActionLocationEventDelegate? OnUseActionLocation;
    public event CastBeginEventDelegate? OnCastBegin;
    public event CastInterruptEventDelegate? OnCastInterrupt;
    public event ReceiveActionEffectEventDelegate? OnReceiveActionEffect;
    public event Action? OnUpdate;
    public event Action? OnNetworkMessage;

    public ActionManagerLayout* ActionManager { get; }

    public void Update() => OnUpdate?.Invoke();

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        OnUseActionLocation = null;
        OnCastBegin = null;
        OnCastInterrupt = null;
        OnReceiveActionEffect = null;
        OnUpdate = null;
        OnNetworkMessage = null;

        _useActionLocationHook.Dispose();
        _castBeginHook.Dispose();
        _castInterruptHook.Dispose();
        _receiveActionEffectHook.Dispose();
        _sendPacketHook.Dispose();
    }

    private byte UseActionLocationDetour(
        nint actionManager,
        uint actionType,
        uint actionId,
        ulong targetedActorId,
        nint vectorLocation,
        uint param,
        byte ret)
    {
        var result = _useActionLocationHook.Original(
            actionManager, actionType, actionId, targetedActorId, vectorLocation, param, ret);
        OnUseActionLocation?.Invoke(
            actionManager, actionType, actionId, targetedActorId, vectorLocation, param, result);
        return result;
    }

    private void CastBeginDetour(uint entityId, ActorCastPacket* packet)
    {
        _castBeginHook.Original(entityId, packet);
        if (entityId != _context.ObjectTable.LocalPlayer?.EntityId)
            return;

        OnCastBegin?.Invoke(entityId);
        _invokeCastInterrupt = true;
    }

    private void CastInterruptDetour(nint actionManager)
    {
        _castInterruptHook.Original(actionManager);
        if (!_invokeCastInterrupt)
            return;

        OnCastInterrupt?.Invoke(actionManager);
        _invokeCastInterrupt = false;
    }

    private void ReceiveActionEffectDetour(
        uint casterEntityId,
        Character* casterPtr,
        Vector3* targetPos,
        ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects,
        GameObjectId* targetEntityIds)
    {
        var oldLock = ActionManager->AnimationLock;
        _receiveActionEffectHook.Original(
            casterEntityId, casterPtr, targetPos, header, effects, targetEntityIds);
        OnReceiveActionEffect?.Invoke(
            casterEntityId, casterPtr, targetPos, header, effects, targetEntityIds,
            oldLock, ActionManager->AnimationLock);
    }

    private bool SendPacketDetour(ZoneClient* zoneClient, nint packet, uint a3, uint a4, bool a5)
    {
        OnNetworkMessage?.Invoke();
        return _sendPacketHook.Original(zoneClient, packet, a3, a4, a5);
    }
}

using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using System;

namespace AzusSecretVault.Flash;

/// <summary>
/// Native hooks that report the local player's emotes and actions. Both hooks call the
/// original first, so game behaviour is never blocked even when a subscriber throws.
/// </summary>
internal sealed unsafe class FlashGameHooks : IDisposable
{
    public event Action<uint>? LocalPlayerActionUsed;

    public event Action<ushort>? LocalPlayerEmoteExecuted;

    private readonly IPluginLog _log;
    private Hook<UseActionDelegate>? _useActionHook;
    private Hook<ExecuteEmoteDelegate>? _executeEmoteHook;

    private delegate bool UseActionDelegate(
        ActionManager* thisPtr,
        ActionType actionType,
        uint actionId,
        ulong targetId,
        uint extraParam,
        ActionManager.UseActionMode mode,
        uint comboRouteId,
        bool* outOptAreaTargeted);

    private delegate bool ExecuteEmoteDelegate(
        EmoteManager* thisPtr,
        ushort emoteId,
        EmoteController.PlayEmoteOption* playEmoteOption);

    public FlashGameHooks(IGameInteropProvider hooks, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(log);

        _log = log;

        try
        {
            _useActionHook = hooks.HookFromAddress<UseActionDelegate>(
                (nint)ActionManager.MemberFunctionPointers.UseAction,
                UseActionDetour);
            _useActionHook.Enable();
            _log.Information("Flash: ActionManager.UseAction hook enabled.");
        }
#pragma warning disable CA1031 // A missing hook must only disable action triggers.
        catch (Exception ex)
        {
            _log.Error(ex, "Flash: could not hook ActionManager.UseAction; action triggers are unavailable.");
        }
#pragma warning restore CA1031

        try
        {
            _executeEmoteHook = hooks.HookFromAddress<ExecuteEmoteDelegate>(
                (nint)EmoteManager.MemberFunctionPointers.ExecuteEmote,
                ExecuteEmoteDetour);
            _executeEmoteHook.Enable();
            _log.Information("Flash: EmoteManager.ExecuteEmote hook enabled.");
        }
#pragma warning disable CA1031 // A missing hook must only disable native emote detection.
        catch (Exception ex)
        {
            _log.Error(ex, "Flash: could not hook EmoteManager.ExecuteEmote; native emote detection is unavailable.");
        }
#pragma warning restore CA1031
    }

    public void Dispose()
    {
        _useActionHook?.Disable();
        _useActionHook?.Dispose();
        _useActionHook = null;
        _executeEmoteHook?.Disable();
        _executeEmoteHook?.Dispose();
        _executeEmoteHook = null;
        LocalPlayerActionUsed = null;
        LocalPlayerEmoteExecuted = null;
    }

    private bool UseActionDetour(
        ActionManager* thisPtr,
        ActionType actionType,
        uint actionId,
        ulong targetId,
        uint extraParam,
        ActionManager.UseActionMode mode,
        uint comboRouteId,
        bool* outOptAreaTargeted)
    {
        var result = _useActionHook!.Original(
            thisPtr, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);

        try
        {
            if (result)
                LocalPlayerActionUsed?.Invoke(actionId);
        }
#pragma warning disable CA1031 // A subscriber error must not affect the game call.
        catch (Exception ex)
        {
            _log.Error(ex, "Flash: error in a LocalPlayerActionUsed subscriber.");
        }
#pragma warning restore CA1031

        return result;
    }

    private bool ExecuteEmoteDetour(
        EmoteManager* thisPtr,
        ushort emoteId,
        EmoteController.PlayEmoteOption* playEmoteOption)
    {
        var result = _executeEmoteHook!.Original(thisPtr, emoteId, playEmoteOption);

        try
        {
            LocalPlayerEmoteExecuted?.Invoke(emoteId);
        }
#pragma warning disable CA1031 // A subscriber error must not affect the game call.
        catch (Exception ex)
        {
            _log.Error(ex, "Flash: error in a LocalPlayerEmoteExecuted subscriber.");
        }
#pragma warning restore CA1031

        return result;
    }
}

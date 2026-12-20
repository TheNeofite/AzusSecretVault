using AzusSecretVault.Core;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.ReActionEx;

/// <summary>
/// Shared action pipeline of the ReActionEX port. One UseAction hook feeds every feature so
/// they can inspect and modify the same call in a defined order.
/// </summary>
internal sealed unsafe class ReActionExCore : IDisposable
{
    public const ulong InvalidObjectId = 0xE0000000;

    public delegate void PreUseActionDelegate(
        ActionManager* actionManager,
        ref ActionType actionType,
        ref uint actionId,
        ref ulong targetId,
        ref uint param,
        ref uint useType,
        ref int pvp);

    public delegate void PreActionStackDelegate(
        ActionManager* actionManager,
        ref ActionType actionType,
        ref uint actionId,
        ref uint adjustedActionId,
        ref ulong targetId,
        uint param,
        uint useType,
        ref int pvp,
        ref bool? result);

    public delegate void PostActionStackDelegate(
        ActionManager* actionManager,
        ActionType actionType,
        uint actionId,
        uint adjustedActionId,
        ref ulong targetId,
        uint param,
        uint useType,
        int pvp);

    public delegate void PostUseActionDelegate(
        ActionManager* actionManager,
        ActionType actionType,
        uint actionId,
        uint adjustedActionId,
        ulong targetId,
        uint param,
        uint useType,
        int pvp,
        bool result);

    public event PreUseActionDelegate? PreUseAction;
    public event PreActionStackDelegate? PreActionStack;
    public event PostActionStackDelegate? PostActionStack;
    public event PostUseActionDelegate? PostUseAction;

    private readonly ModuleContext _context;
    private readonly Hook<UseActionDelegate>? _useActionHook;
    private bool _disposed;

    public ReActionExCore(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        ActionSheet = context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()
            ?.Where(i => i.ClassJobCategory.RowId > 0
                && (i.ActionCategory.RowId <= 4 || i.ActionCategory.RowId == 9 || i.ActionCategory.RowId == 15)
                && i.RowId > 8)
            .ToDictionary(i => i.RowId, i => i)
            ?? [];
        MountActionSheet = context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()
            ?.Where(i => i.ActionCategory.RowId == 12)
            .ToDictionary(i => i.RowId, i => i)
            ?? [];

        try
        {
            _useActionHook = context.GameInteropProvider.HookFromAddress<UseActionDelegate>(
                (nint)ActionManager.MemberFunctionPointers.UseAction,
                UseActionDetour);
        }
#pragma warning disable CA1031 // A missing hook must only disable the affected features.
        catch (Exception ex)
        {
            context.PluginLog.Error(ex, "ReActionEX: could not hook ActionManager.UseAction.");
        }
#pragma warning restore CA1031
    }

    public IReadOnlyDictionary<uint, Lumina.Excel.Sheets.Action> ActionSheet { get; }

    public IReadOnlyDictionary<uint, Lumina.Excel.Sheets.Action> MountActionSheet { get; }

    public static ActionManager* Manager => FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();

    public Camera* WorldCamera => CameraManager.Instance()->Camera;

    public void EnableHook() => _useActionHook?.Enable();

    public void DisableHook() => _useActionHook?.Disable();

    public ulong GetObjectId(GameObject* obj) => obj == null ? InvalidObjectId : obj->GetGameObjectId().Id;

    public static float GcdRecastTime => Math.Min(
        ActionManager.GetAdjustedRecastTime(ActionType.Action, 9, true),
        ActionManager.GetAdjustedRecastTime(ActionType.Action, 14, true));

    public bool CallOriginal(
        ActionManager* actionManager,
        ActionType actionType,
        uint actionId,
        ulong targetId,
        uint param,
        ActionManager.UseActionMode mode,
        uint comboRouteId,
        bool* outOptAreaTargeted)
        => _useActionHook != null && _useActionHook.Original(actionManager, actionType, actionId, targetId, param, mode, comboRouteId, outOptAreaTargeted);

    public bool InvokePipeline(
        ActionManager* actionManager,
        ActionType actionType,
        uint actionId,
        ulong targetId,
        uint param,
        uint useType,
        int pvp)
        => RunPipeline(actionManager, actionType, actionId, targetId, param, useType, pvp, 0, null);

    public bool CanUseActionOnGameObject(uint actionId, GameObject* target)
        => ActionManager.CanUseActionOnTarget(actionId, target)
            || _context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()?.GetRowOrDefault(actionId) is { TargetArea: true };

    public bool IsActionOutOfRange(uint actionId, GameObject* target)
    {
        var player = _context.ObjectTable.LocalPlayer;
        return player is not null && target != null
            && ActionManager.GetActionInRangeOrLoS(actionId, (GameObject*)player.Address, target) == 566;
    }

    private bool UseActionDetour(
        ActionManager* actionManager,
        ActionType actionType,
        uint actionId,
        ulong targetId,
        uint extraParam,
        ActionManager.UseActionMode mode,
        uint comboRouteId,
        bool* outOptAreaTargeted)
        => RunPipeline(actionManager, actionType, actionId, targetId, extraParam, (uint)mode, 0, comboRouteId, outOptAreaTargeted);

    private bool RunPipeline(
        ActionManager* actionManager,
        ActionType actionType,
        uint actionId,
        ulong targetId,
        uint extraParam,
        uint useType,
        int pvp,
        uint comboRouteId,
        bool* outOptAreaTargeted)
    {
        try
        {
            if (_context.ObjectTable.LocalPlayer is null)
                return _useActionHook!.Original(actionManager, actionType, actionId, targetId, extraParam, (ActionManager.UseActionMode)useType, comboRouteId, outOptAreaTargeted);

            var param = extraParam;

            // 100 marks an action queued from a macro; the pipeline and the game expect 0.
            if (useType == 100)
                useType = 0;

            PreUseAction?.Invoke(actionManager, ref actionType, ref actionId, ref targetId, ref param, ref useType, ref pvp);

            var adjustedActionId = actionType == ActionType.Action
                ? actionManager->GetAdjustedActionId(actionId)
                : actionId;

            bool? result = null;
            PreActionStack?.Invoke(actionManager, ref actionType, ref actionId, ref adjustedActionId, ref targetId, param, useType, ref pvp, ref result);
            if (result.HasValue)
                return result.Value;

            PostActionStack?.Invoke(actionManager, actionType, actionId, adjustedActionId, ref targetId, param, useType, pvp);

            var ret = _useActionHook!.Original(actionManager, actionType, actionId, targetId, param, (ActionManager.UseActionMode)useType, comboRouteId, outOptAreaTargeted);

            PostUseAction?.Invoke(actionManager, actionType, actionId, adjustedActionId, targetId, param, useType, pvp, ret);
            return ret;
        }
#pragma warning disable CA1031 // The game call must always run even when a feature fails.
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "ReActionEX: the action pipeline failed; calling the original action.");
            return _useActionHook!.Original(actionManager, actionType, actionId, targetId, extraParam, (ActionManager.UseActionMode)useType, comboRouteId, outOptAreaTargeted);
        }
#pragma warning restore CA1031
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        PreUseAction = null;
        PreActionStack = null;
        PostActionStack = null;
        PostUseAction = null;

        _useActionHook?.Disable();
        _useActionHook?.Dispose();
        GC.SuppressFinalize(this);
    }

    private delegate bool UseActionDelegate(
        ActionManager* actionManager,
        ActionType actionType,
        uint actionId,
        ulong targetId,
        uint extraParam,
        ActionManager.UseActionMode mode,
        uint comboRouteId,
        bool* outOptAreaTargeted);
}

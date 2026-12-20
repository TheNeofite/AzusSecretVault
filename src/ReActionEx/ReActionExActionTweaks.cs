// Source of these features:
// - Feature ids: AutoDismount, AutoTarget, CameraRelativeActions, FrameAlignment
// - Plugin: ReActionEX
// - Original authors: UnknownX (ReAction), Taurenkey (ReActionEX)
// - Repository: https://github.com/Taurenkey/ReActionEX
// - Reviewed version: 1.0.1.2
// - Reviewed commit: 63582cf780112539e03a893e4477950137407b10
// - Upstream files: ReAction/Modules/AutoDismount.cs, AutoTarget.cs, CameraRelativeActions.cs, FrameAlignment.cs
// - Adaptation: Vault Tweaks options. Camera-relative rotation is mapped to Camera.DirH because the
//   upstream Hypostasis camera fields are not part of the public client structs.

using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Newtonsoft.Json.Linq;
using System;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace AzusSecretVault.ReActionEx;

/// <summary>ActionManager fields not yet exposed by ClientStructs, overlaid on the native instance.</summary>
[StructLayout(LayoutKind.Explicit)]
internal struct ReActionExActionManagerLayout
{
    [FieldOffset(0x08)] public float AnimationLock;
    [FieldOffset(0x68)] public bool IsQueued;
    [FieldOffset(0x6C)] public ActionType QueuedActionType;
    [FieldOffset(0x70)] public uint QueuedActionId;
    [FieldOffset(0x120)] public ushort CurrentSequence;
    [FieldOffset(0x5FC)] public bool IsGcdRecastActive;
    [FieldOffset(0x600)] public uint CurrentGcdAction;
    [FieldOffset(0x604)] public float ElapsedGcdRecastTime;
    [FieldOffset(0x608)] public float GcdRecastTime;
}

/// <summary>Dismounts automatically when an action is used while mounted, then replays the action.</summary>
internal sealed unsafe class ReActionExAutoDismountTweak : ReActionExTweak
{
    public const string FeatureId = "AutoDismount";

    private readonly Stopwatch _timer = new();
    private bool _mountActionQueued;
    private (ActionType Type, uint Id, ulong TargetId, uint UseType, int Pvp) _queued;

    public ReActionExAutoDismountTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Auto dismount";

    public override string Description =>
        "Dismounts automatically when you use an action while mounted, then uses the action again.";

    protected override void OnEnable()
    {
        Core.PreActionStack += OnPreActionStack;
        Track(Context.SubscribeFrameworkUpdate(Update));
    }

    protected override void OnDisable()
    {
        Core.PreActionStack -= OnPreActionStack;
        _mountActionQueued = false;
        _timer.Stop();
    }

    private void OnPreActionStack(ActionManager* actionManager, ref ActionType actionType, ref uint actionId,
        ref uint adjustedActionId, ref ulong targetId, uint param, uint useType, ref int pvp, ref bool? result)
    {
        if (!Context.Condition[ConditionFlag.Mounted]
            || !CheckAction(actionType, actionId, adjustedActionId)
            || actionManager->GetActionStatus(actionType, actionId, targetId, false, false) == 0)
            return;

        var dismounted = Core.CallOriginal(actionManager, ActionType.GeneralAction, 23, 0, 0, ActionManager.UseActionMode.None, 0, null);
        result = dismounted;
        if (!dismounted)
            return;

        _mountActionQueued = true;
        _queued = (actionType, actionId, targetId, useType, pvp);
        _timer.Restart();
    }

    private void Update()
    {
        if (!_mountActionQueued || Context.Condition[ConditionFlag.Mounted])
            return;

        if (_timer.ElapsedMilliseconds <= 2000)
        {
            Core.InvokePipeline(ReActionExCore.Manager, _queued.Type, _queued.Id, _queued.TargetId, 0, _queued.UseType, _queued.Pvp);
        }

        _mountActionQueued = false;
        _timer.Stop();
    }

    private bool CheckAction(ActionType actionType, uint actionId, uint adjustedActionId) => (uint)actionType switch
    {
        1 when !Core.MountActionSheet.ContainsKey(adjustedActionId) && actionId is not (5 or 6) => true,
        5 when actionId is 3 or 4 => true,
        _ => false,
    };
}

/// <summary>Swaps the target to a hostile in front of the camera when the current target is invalid.</summary>
internal sealed unsafe class ReActionExAutoTargetTweak : ReActionExTweak
{
    public const string FeatureId = "AutoTarget";

    public ReActionExAutoTargetTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Auto target";

    public override string Description =>
        "Swaps to a hostile target in front of the camera when the current target is not valid for the action.";

    public override bool HasSettings => true;

    protected override void OnEnable() => Core.PostActionStack += OnPostActionStack;

    protected override void OnDisable() => Core.PostActionStack -= OnPostActionStack;

    public override void DrawSettings()
    {
        var changeTarget = GetBool("EnableAutoChangeTarget");
        if (ImGui.Checkbox("Always target the nearest enemy", ref changeTarget))
        {
            SetValue("EnableAutoChangeTarget", changeTarget);
            SaveConfig();
        }

        var ignoreCamera = GetBool("IgnoreCamera");
        if (ImGui.Checkbox("Ignore the camera cone", ref ignoreCamera))
        {
            SetValue("IgnoreCamera", ignoreCamera);
            SaveConfig();
        }
    }

    private void OnPostActionStack(ActionManager* actionManager, ActionType actionType, uint actionId,
        uint adjustedActionId, ref ulong targetId, uint param, uint useType, int pvp)
    {
        if (actionType != ActionType.Action)
            return;

        var targetObject = Context.TargetManager.Target is { } current ? (GameObject*)current.Address : null;
        GameObject* resolvedObject = null;
        foreach (var obj in Context.ObjectTable)
        {
            if (obj.GameObjectId != targetId)
                continue;

            resolvedObject = (GameObject*)obj.Address;
            break;
        }
        if ((!GetBool("EnableAutoChangeTarget") && targetObject != null)
            || (targetId != ReActionExCore.InvalidObjectId && resolvedObject != targetObject)
            || Core.CanUseActionOnGameObject(adjustedActionId, targetObject)
            || !Core.ActionSheet.TryGetValue(adjustedActionId, out var action)
            || !action.CanTargetHostile)
            return;

        TargetEnemy();
        if (Context.TargetManager.Target is not { } target)
            return;

        targetId = Core.GetObjectId((GameObject*)target.Address);
    }

    private void TargetEnemy()
    {
        var player = Context.ObjectTable.LocalPlayer;
        var camera = Core.WorldCamera;
        if (player is null || camera is null)
            return;

        var ignoreCamera = GetBool("IgnoreCamera");
        var hRotation = camera->DirH + MathF.PI * 1.5f;
        const double doublePi = Math.PI * 2;
        const double halfCone = Math.PI * 0.35;
        var minRotation = (hRotation + doublePi - halfCone) % doublePi;
        var maxRotation = (hRotation + halfCone) % doublePi;

        static bool IsBetween(double value, double min, double max)
            => min > max ? value >= min || value <= max : value >= min && value <= max;

        IGameObject? closest = null;
        var closestDistance = float.MaxValue;
        foreach (var obj in Context.ObjectTable)
        {
            if (obj.ObjectKind is not (ObjectKind.Pc or ObjectKind.BattleNpc))
                continue;

            if (obj is not IBattleChara battleChara || battleChara.CurrentHp == 0)
                continue;

            var distance = Vector3.Distance(player.Position, obj.Position);
            if (distance > 30f || distance >= closestDistance)
                continue;

            if (!Core.CanUseActionOnGameObject(7, (GameObject*)obj.Address))
                continue;

            var positionDiff = obj.Position - player.Position;
            var angle = Math.Atan2(-positionDiff.Z, positionDiff.X) + Math.PI;
            if (!ignoreCamera && !IsBetween(angle, minRotation, maxRotation))
                continue;

            closest = obj;
            closestDistance = distance;
        }

        if (closest != null)
            Context.TargetManager.Target = closest;
    }
}

/// <summary>Rotates the character toward the camera before directional and dash actions.</summary>
internal sealed unsafe class ReActionExCameraRelativeActionsTweak : ReActionExTweak
{
    public const string FeatureId = "CameraRelativeActions";

    public ReActionExCameraRelativeActionsTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Camera relative actions";

    public override string Description =>
        "Turns the character toward the camera before directional actions and dashes.";

    public override bool HasSettings => true;

    protected override void OnEnable() => Core.PostActionStack += OnPostActionStack;

    protected override void OnDisable() => Core.PostActionStack -= OnPostActionStack;

    public override void DrawSettings()
    {
        Toggle("Directionals (channels, cones, rectangles)", "EnableCameraRelativeDirectionals");
        Toggle("Dashes", "EnableCameraRelativeDashes");
        Toggle("Keep backward dashes backward", "EnableNormalBackwardDashes");
        Toggle("Reverse backward dashes", "EnableReverseBackwardDashes");
    }

    private void Toggle(string label, string key)
    {
        var value = GetBool(key);
        if (ImGui.Checkbox(label, ref value))
        {
            SetValue(key, value);
            SaveConfig();
        }
    }

    private void OnPostActionStack(ActionManager* actionManager, ActionType actionType, uint actionId,
        uint adjustedActionId, ref ulong targetId, uint param, uint useType, int pvp)
    {
        if (!CheckAction(adjustedActionId)
            || actionManager->GetActionStatus(actionType, adjustedActionId) != 0
            || actionManager->AnimationLock != 0)
            return;

        var camera = Core.WorldCamera;
        var player = Context.ObjectTable.LocalPlayer;
        if (camera is null || player is null)
            return;

        if (!Core.ActionSheet.TryGetValue(adjustedActionId, out var action))
            return;

        var reverse = action.BehaviourType is 3 or 4 && GetBool("EnableReverseBackwardDashes");
        var rotation = camera->DirH + MathF.PI;
        if (reverse)
            rotation += MathF.PI;

        ((GameObject*)player.Address)->SetRotation(rotation);
    }

    private bool CheckAction(uint adjustedActionId)
    {
        if (!Core.ActionSheet.TryGetValue(adjustedActionId, out var action))
            return false;

        if (GetBool("EnableCameraRelativeDirectionals")
            && action.IsPlayerAction
            && (action.AutoAttackBehaviour == 6 || (action.CastType is 3 or 4 && action.CanTargetSelf)))
            return true;

        if (!GetBool("EnableCameraRelativeDashes"))
            return false;

        if (!action.AffectsPosition && adjustedActionId != 29494)
            return false;

        if (!action.CanTargetSelf)
            return false;

        if (GetBool("EnableNormalBackwardDashes") && action.BehaviourType is 3 or 4)
            return false;

        return action.BehaviourType > 1;
    }
}

/// <summary>Aligns the frame to the remaining animation lock and GCD.</summary>
internal sealed unsafe class ReActionExFrameAlignmentTweak : ReActionExTweak
{
    public const string FeatureId = "FrameAlignment";

    private readonly Stopwatch _timer = new();

    public ReActionExFrameAlignmentTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Frame alignment";

    public override string Description =>
        "Blocks the main thread briefly so actions land exactly at the end of the animation lock or GCD.";

    protected override void OnEnable() => Track(Context.SubscribeFrameworkUpdate(Update));

    protected override void OnDisable() => _timer.Stop();

    private void Update()
    {
        if (_timer.IsRunning)
        {
            var elapsedTime = _timer.ElapsedTicks / (double)Stopwatch.Frequency;
            var layout = (ReActionExActionManagerLayout*)ReActionExCore.Manager;
            if (layout != null)
            {
                var remainingAnimationLock = layout->AnimationLock - elapsedTime;
                var remainingGcd = layout->GcdRecastTime - layout->ElapsedGcdRecastTime - elapsedTime;
                var blockDuration = 0d;

                if (remainingAnimationLock > 0 && remainingAnimationLock <= elapsedTime * 1.1)
                    blockDuration = Math.Round(remainingAnimationLock * Stopwatch.Frequency);

                if (remainingGcd > 0 && remainingGcd <= elapsedTime * 1.1)
                {
                    var newBlockDuration = Math.Round(remainingGcd * Stopwatch.Frequency);
                    if (newBlockDuration > blockDuration)
                        blockDuration = newBlockDuration;
                }

                if (blockDuration > 0)
                {
                    _timer.Restart();
                    while (_timer.ElapsedTicks < blockDuration)
                    {
                    }
                }
            }
        }

        _timer.Restart();
    }
}

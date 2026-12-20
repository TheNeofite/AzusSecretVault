// Source of this feature:
// - Feature id: QueueAdjustments
// - Plugin: ReActionEX
// - Original authors: UnknownX (ReAction), Taurenkey (ReActionEX)
// - Repository: https://github.com/Taurenkey/ReActionEX
// - Reviewed version: 1.0.1.2
// - Reviewed commit: 63582cf780112539e03a893e4477950137407b10
// - Upstream files: ReAction/Modules/QueueAdjustments.cs, ReAction/Hypostasis/Game/Structures/ActionManager.cs
// - Adaptation: Vault Tweaks option. The can-queue hook is resolved by signature; recast details use
//   the public ClientStructs accessors instead of the upstream raw offsets.

using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using Newtonsoft.Json.Linq;
using System;
using System.Diagnostics;

namespace AzusSecretVault.ReActionEx;

/// <summary>Adjusts the action queue threshold and can requeue actions that are about to expire.</summary>
internal sealed unsafe class ReActionExQueueAdjustmentsTweak : ReActionExTweak
{
    public const string FeatureId = "QueueAdjustments";

    private const string CanQueueActionSignature = "E8 ?? ?? ?? ?? 84 C0 0F 84 ?? ?? ?? ?? F6 05 ?? ?? ?? ?? ?? 74 2A";

    private readonly Stopwatch _lastUsedTimer = new();
    private Hook<CanQueueActionDelegate>? _hook;
    private bool _isRequeuing;
    private uint _lastUsedActionId;

    public ReActionExQueueAdjustmentsTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Queue adjustments";

    public override string Description =>
        "Changes when actions are queued and can requeue an action before its queue expires.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        if (!Context.SigScanner.TryScanText(CanQueueActionSignature, out var address) || address == nint.Zero)
            throw new InvalidOperationException("ReActionEX: the can-queue signature was not found in this game version.");

        var function = address + 5 + *(int*)(address + 1);
        _hook = Context.GameInteropProvider.HookFromAddress<CanQueueActionDelegate>(function, CanQueueActionDetour);
        Track(_hook);
        _hook.Enable();

        Core.PostActionStack += OnPostActionStack;
        Core.PostUseAction += OnPostUseAction;
    }

    protected override void OnDisable()
    {
        Core.PostActionStack -= OnPostActionStack;
        Core.PostUseAction -= OnPostUseAction;
        _hook?.Disable();
        _hook = null;
        _isRequeuing = false;
    }

    public override void DrawSettings()
    {
        Toggle("Requeue actions", "EnableRequeuing");
        Toggle("Scale threshold with the GCD", "EnableGCDAdjustedQueueThreshold");

        var threshold = GetFloat("QueueThreshold", 0.5f);
        if (ImGui.SliderFloat("Queue threshold", ref threshold, 0f, 1.5f, "%.2f s"))
        {
            SetValue("QueueThreshold", threshold);
            SaveConfig();
        }

        var lockThreshold = GetFloat("QueueLockThreshold", 0.5f);
        if (ImGui.SliderFloat("Requeue threshold", ref lockThreshold, 0f, 1.5f, "%.2f s"))
        {
            SetValue("QueueLockThreshold", lockThreshold);
            SaveConfig();
        }

        var lockout = GetFloat("QueueActionLockout");
        if (ImGui.SliderFloat("Double-press lockout", ref lockout, 0f, 2f, "%.2f s"))
        {
            SetValue("QueueActionLockout", lockout);
            SaveConfig();
        }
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
        var layout = (ReActionExActionManagerLayout*)actionManager;
        if (!GetBool("EnableRequeuing") || !layout->IsQueued)
            return;

        var queuedActionId = layout->QueuedActionType == ActionType.Action
            ? actionManager->GetAdjustedActionId(layout->QueuedActionId)
            : layout->QueuedActionId;
        if (GetRemainingActionRecast(actionManager, (uint)layout->QueuedActionType, queuedActionId) is { } remaining
            && remaining <= GetFloat("QueueLockThreshold", 0.5f))
            return;

        layout->IsQueued = false;
        _isRequeuing = true;
    }

    private void OnPostUseAction(ActionManager* actionManager, ActionType actionType, uint actionId,
        uint adjustedActionId, ulong targetId, uint param, uint useType, int pvp, bool result)
    {
        var layout = (ReActionExActionManagerLayout*)actionManager;
        if (result && (useType == 1 || !layout->IsQueued))
        {
            _lastUsedActionId = adjustedActionId;
            _lastUsedTimer.Restart();
        }

        if (!_isRequeuing)
            return;

        if (!result)
            layout->IsQueued = true;

        _isRequeuing = false;
    }

    private byte CanQueueActionDetour(ActionManager* actionManager, uint actionType, uint actionId)
    {
        var sameAction = actionType == 1
            ? actionManager->GetAdjustedActionId(_lastUsedActionId) == actionManager->GetAdjustedActionId(actionId)
            : _lastUsedActionId == actionId;
        float threshold = sameAction && _lastUsedTimer.Elapsed.TotalSeconds < GetFloat("QueueActionLockout")
            ? 0
            : GetBool("EnableGCDAdjustedQueueThreshold")
                ? GetFloat("QueueThreshold", 0.5f) * ReActionExCore.GcdRecastTime / 2500f
                : GetFloat("QueueThreshold", 0.5f);

        return GetRemainingActionRecast(actionManager, actionType, actionId) is { } remaining && remaining <= threshold
            ? (byte)1
            : (byte)0;
    }

    private static float? GetRemainingActionRecast(ActionManager* actionManager, uint actionType, uint actionId)
    {
        var detail = actionManager->GetRecastGroupDetail(actionManager->GetRecastGroup((int)actionType, actionId));
        if (detail == null)
            return null;

        var additionalDetail = actionManager->GetRecastGroupDetail(
            actionManager->GetAdditionalRecastGroup((ActionType)actionType, actionId));
        var additionalRemaining = additionalDetail != null && additionalDetail->IsActive
            ? additionalDetail->Total - additionalDetail->Elapsed
            : 0;

        if (!detail->IsActive)
            return additionalRemaining;

        var maxCharges = ActionManager.GetMaxCharges(
            ActionManager.GetSpellIdForAction((ActionType)actionType, actionId), 90);
        if (maxCharges == 0)
            maxCharges = 1;

        var recastRemaining = detail->Total / maxCharges - detail->Elapsed;
        return recastRemaining > additionalRemaining ? recastRemaining : additionalRemaining;
    }

    private delegate byte CanQueueActionDelegate(ActionManager* actionManager, uint actionType, uint actionId);
}

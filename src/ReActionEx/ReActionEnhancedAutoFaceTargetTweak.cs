// Source of this feature:
// - Feature id: EnhancedAutoFaceTarget
// - Plugin: ReActionEX
// - Original authors: UnknownX (ReAction), Taurenkey (ReActionEX)
// - Repository: https://github.com/Taurenkey/ReActionEX
// - Reviewed version: 1.0.1.2
// - Reviewed commit: 63582cf780112539e03a893e4477950137407b10
// - Upstream files: ReAction/Modules/EnhancedAutoFaceTarget.cs, ReAction/Game.cs, ReAction/Hypostasis/Game/AsmPatch.cs
// - Adaptation: Vault Tweaks option on the shared ReActionEX action pipeline. The standalone
//   /reaction command becomes the /azu reaction module.

using AzusSecretVault.Core;
using FFXIVClientStructs.FFXIV.Client.Game;
using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.ReActionEx;

/// <summary>
/// Removes the forced character turn for actions that do not need to face their target,
/// including ground-targeted actions. Port of ReActionEX's Enhanced Auto Face Target.
/// </summary>
internal sealed unsafe class ReActionEnhancedAutoFaceTargetTweak : ReActionExTweak
{
    public const string FeatureId = "EnhancedAutoFaceTarget";

    // jmp 1Ch: nop the facing check and jump over the original turn.
    private const string RemoveAutoFaceTargetSignature = "80 7E 34 06 75 1E 48 8D 0D";
    private static readonly byte[] RemoveAutoFaceTargetBytes = [0x90, 0x90, 0x90, 0x90, 0xEB, 0x1C];

    // jz -> jmp: never take the ground-target facing branch.
    private const string RemoveAutoFaceGroundTargetSignature = "41 80 7E 34 06 74 22 48 8D 8E";
    private static readonly byte[] RemoveAutoFaceGroundTargetBytes = [0x90, 0x90, 0x90, 0x90, 0x90, 0xEB];

    private ReActionExAsmPatch? _removeAutoFaceTarget;
    private ReActionExAsmPatch? _removeAutoFaceGroundTarget;

    public ReActionEnhancedAutoFaceTargetTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Enhanced auto face target";

    public override string Description =>
        "Skips the forced character turn for actions that do not need to face their target, including ground targets.";

    protected override void OnEnable()
    {
        _removeAutoFaceTarget = CreatePatch("auto face target", RemoveAutoFaceTargetSignature, RemoveAutoFaceTargetBytes);
        _removeAutoFaceGroundTarget = CreatePatch("auto face ground target", RemoveAutoFaceGroundTargetSignature, RemoveAutoFaceGroundTargetBytes);
        Track(_removeAutoFaceTarget);
        Track(_removeAutoFaceGroundTarget);

        _removeAutoFaceGroundTarget.Enable();
        Core.PostActionStack += OnPostActionStack;
    }

    protected override void OnDisable()
    {
        Core.PostActionStack -= OnPostActionStack;
        _removeAutoFaceTarget?.Disable();
        _removeAutoFaceGroundTarget?.Disable();
        _removeAutoFaceTarget = null;
        _removeAutoFaceGroundTarget = null;
    }

    private void OnPostActionStack(
        ActionManager* actionManager,
        ActionType actionType,
        uint actionId,
        uint adjustedActionId,
        ref ulong targetId,
        uint param,
        uint useType,
        int pvp)
    {
        var removeFacing = Context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()
            ?.GetRowOrDefault(adjustedActionId) is { NeedToFaceTarget: false };
        _removeAutoFaceTarget?.Toggle(removeFacing);
    }
}

// Source of these features:
// - Feature ids: QueueMore, GroundTargetQueuing, Fractionality, UnassignableActions
// - Plugin: ReActionEX
// - Original authors: UnknownX (ReAction), Taurenkey (ReActionEX)
// - Repository: https://github.com/Taurenkey/ReActionEX
// - Reviewed version: 1.0.1.2
// - Reviewed commit: 63582cf780112539e03a893e4477950137407b10
// - Upstream files: ReAction/Modules/QueueMore.cs, ReAction/Game.cs, ReAction/Configuration.cs
// - Adaptation: Vault Tweaks options with independent switches.

using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.ReActionEx;

/// <summary>Allows queuing more actions (items and limit breaks) than the game normally does.</summary>
internal sealed unsafe class ReActionExQueueMoreTweak : ReActionExTweak
{
    public const string FeatureId = "QueueMore";

    private const string PatchSignature = "0F B6 49 22 83 E9 02 74";

    private ReActionExAsmPatch? _patch;
    private ushort _lastLimitBreakSequence;

    public ReActionExQueueMoreTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Queue more actions";

    public override string Description =>
        "Allows queuing items and limit breaks like other actions.";

    protected override void OnEnable()
    {
        _patch = CreatePatch("queue more", PatchSignature, [0x90, 0xE9], 7);
        Track(_patch);

        Core.PreUseAction += OnPreUseAction;
        Core.PostActionStack += OnPostActionStack;
        Core.PostUseAction += OnPostUseAction;
    }

    protected override void OnDisable()
    {
        Core.PreUseAction -= OnPreUseAction;
        Core.PostActionStack -= OnPostActionStack;
        Core.PostUseAction -= OnPostUseAction;
        _patch?.Disable();
        _patch = null;
    }

    private void OnPreUseAction(ActionManager* actionManager, ref ActionType actionType, ref uint actionId,
        ref ulong targetId, ref uint param, ref uint useType, ref int pvp)
    {
        if (useType != 1)
            return;

        if (actionType == ActionType.Item)
            param = 65535;
    }

    private void OnPostActionStack(ActionManager* actionManager, ActionType actionType, uint actionId,
        uint adjustedActionId, ref ulong targetId, uint param, uint useType, int pvp)
    {
        if (useType != 0 || !CheckAction(actionType, adjustedActionId))
            return;

        _patch?.Enable();
    }

    private void OnPostUseAction(ActionManager* actionManager, ActionType actionType, uint actionId,
        uint adjustedActionId, ulong targetId, uint param, uint useType, int pvp, bool result)
    {
        _patch?.Disable();

        if (result && Context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()
                ?.GetRowOrDefault(adjustedActionId) is { ActionCategory.RowId: 9 or 15 })
        {
            _lastLimitBreakSequence = actionManager->LastUsedActionSequence;
        }
    }

    private bool CheckAction(ActionType actionType, uint adjustedActionId)
    {
        return actionType switch
        {
            ActionType.Action when Context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()
                ?.GetRowOrDefault(adjustedActionId) is { ActionCategory.RowId: 9 or 15 }
                => _lastLimitBreakSequence != ReActionExCore.Manager->LastUsedActionSequence,
            ActionType.Item => true,
            _ => false,
        };
    }
}

/// <summary>Queues ground-targeted actions and optionally skips the manual ground targeting.</summary>
internal sealed unsafe class ReActionExGroundTargetTweak : ReActionExTweak
{
    public const string FeatureId = "GroundTarget";

    private const string PatchSignature = "0F B6 C2 34 01 84 C0 74";
    private static readonly byte[] PatchBytes = [0x90, 0x32, 0xC0];

    private ReActionExAsmPatch? _patch;

    public ReActionExGroundTargetTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Ground target helpers";

    public override string Description =>
        "Queues ground-targeted actions and can place them instantly at the cursor.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _patch = CreatePatch("ground target queuing", PatchSignature, PatchBytes);
        Track(_patch);
        if (GetBool("EnableGroundTargetQueuing"))
            _patch.Enable();
        Core.PostUseAction += OnPostUseAction;
    }

    protected override void OnDisable()
    {
        Core.PostUseAction -= OnPostUseAction;
        _patch?.Disable();
        _patch = null;
    }

    public override void DrawSettings()
    {
        var queue = GetBool("EnableGroundTargetQueuing");
        if (ImGui.Checkbox("Queue ground targets", ref queue))
        {
            SetValue("EnableGroundTargetQueuing", queue);
            SaveConfig();
            if (queue)
                _patch?.Enable();
            else
                _patch?.Disable();
        }

        Toggle("Instant ground target", "EnableInstantGroundTarget");
        Toggle("Keep special instant targets blocked", "EnableBlockMiscInstantGroundTargets");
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

    private void OnPostUseAction(ActionManager* actionManager, ActionType actionType, uint actionId,
        uint adjustedActionId, ulong targetId, uint param, uint useType, int pvp, bool result)
    {
        if (result || !GetBool("EnableInstantGroundTarget"))
            return;

        if ((GetBool("EnableBlockMiscInstantGroundTargets") && (uint)actionType == 11)
            || (useType == 2 && actionType == ActionType.Action)
            || (uint)actionType == 15)
            return;

        actionManager->AreaTargetingExecuteAtCursor = true;
    }
}

/// <summary>Allows decimal / fraction of second wait values in macros.</summary>
internal sealed unsafe class ReActionExFractionalityTweak : ReActionExTweak
{
    public const string FeatureId = "Fractionality";

    private const string WaitSyntaxSignature = "F3 0F 58 05 ?? ?? ?? ?? F3 48 0F 2C C0 69 C8";
    private static readonly byte[] WaitSyntaxBytes =
    [
        0xB8, 0x00, 0x00, 0x7A, 0x44,
        0x66, 0x0F, 0x6E, 0xC8,
        0xF3, 0x0F, 0x59, 0xC1,
        0xF3, 0x48, 0x0F, 0x2C, 0xC8,
        0x90,
        0x90, 0x90, 0x90, 0x90, 0x90,
    ];

    private const string WaitCommandSignature = "F3 0F 58 0D ?? ?? ?? ?? F3 48 0F 2C C1 69 C8";
    private static readonly byte[] WaitCommandBytes =
    [
        0xB8, 0x00, 0x00, 0x7A, 0x44,
        0x66, 0x0F, 0x6E, 0xC0,
        0xF3, 0x0F, 0x59, 0xC8,
        0xF3, 0x48, 0x0F, 0x2C, 0xC9,
        0x90,
        0x89, 0x4B, 0x58,
        0x90, 0x90, 0x90, 0x90, 0x90, 0x90,
        0xEB,
    ];

    private ReActionExAsmPatch? _waitSyntax;
    private ReActionExAsmPatch? _waitCommand;

    public ReActionExFractionalityTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Fractionality";

    public override string Description =>
        "Allows fractions of a second in wait commands and syntax.";

    protected override void OnEnable()
    {
        _waitSyntax = CreatePatch("wait syntax fractionality", WaitSyntaxSignature, WaitSyntaxBytes);
        _waitCommand = CreatePatch("wait command fractionality", WaitCommandSignature, WaitCommandBytes);
        Track(_waitSyntax);
        Track(_waitCommand);
        _waitSyntax.Enable();
        _waitCommand.Enable();
    }

    protected override void OnDisable()
    {
        _waitSyntax?.Disable();
        _waitCommand?.Disable();
        _waitSyntax = null;
        _waitCommand = null;
    }
}

/// <summary>Allows assigning actions that the game normally hides from the hotbar.</summary>
internal sealed unsafe class ReActionExUnassignableActionsTweak : ReActionExTweak
{
    public const string FeatureId = "UnassignableActions";

    private const string PatchSignature = "75 07 32 C0 E9 ?? ?? ?? ?? 48 8B 00";
    private static readonly byte[] PatchBytes = [0xEB];

    private ReActionExAsmPatch? _patch;

    public ReActionExUnassignableActionsTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Unassignable actions";

    public override string Description =>
        "Lets you put actions on your hotbar that the game normally does not allow.";

    protected override void OnEnable()
    {
        _patch = CreatePatch("unassignable actions", PatchSignature, PatchBytes);
        Track(_patch);
        _patch.Enable();
    }

    protected override void OnDisable()
    {
        _patch?.Disable();
        _patch = null;
    }
}

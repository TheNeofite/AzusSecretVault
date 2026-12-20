// Source of these features:
// - Feature ids: Decombos, SpellAutoAttacks
// - Plugin: ReActionEX
// - Original authors: UnknownX (ReAction), Taurenkey (ReActionEX)
// - Repository: https://github.com/Taurenkey/ReActionEX
// - Reviewed version: 1.0.1.2
// - Reviewed commit: 63582cf780112539e03a893e4477950137407b10
// - Upstream files: ReAction/Modules/Decombos.cs, ReAction/Modules/SpellAutoAttacks.cs, ReAction/Game.cs
// - Adaptation: Vault Tweaks options with independent switches.

using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.ReActionEx;

/// <summary>Allows using a combo action without the game replacing it with the combo follow-up.</summary>
internal sealed unsafe class ReActionExDecombosTweak : ReActionExTweak
{
    public const string FeatureId = "Decombos";

    private const uint Meditation = 3546;
    private const uint TheForbiddenChakra = 3547;
    private const uint SteelPeak = 25761;
    private const uint Bunshin = 16493;
    private const uint PhantomKamaitachi = 25774;
    private const uint TheWanderersMinuet = 3559;
    private const uint LiturgyOfTheBell = 25862;
    private const uint EarthlyStar = 7439;
    private const uint MinorArcana = 7443;
    private const uint LordOfCrowns = 7444;
    private const uint LadyOfCrowns = 7445;
    private const uint Geirskogul = 3555;

    private Hook<GetAdjustedActionIdDelegate>? _hook;

    public ReActionExDecombosTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Decombos";

    public override string Description =>
        "Lets you use a combo action directly instead of the game replacing it with the combo follow-up.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _hook = Context.GameInteropProvider.HookFromAddress<GetAdjustedActionIdDelegate>(
            (nint)ActionManager.MemberFunctionPointers.GetAdjustedActionId,
            GetAdjustedActionIdDetour);
        Track(_hook);
        _hook.Enable();
    }

    protected override void OnDisable()
    {
        _hook?.Disable();
        _hook = null;
    }

    public override void DrawSettings()
    {
        Toggle("Meditation / Chakra", "EnableDecomboMeditation");
        Toggle("Bunshin / Phantom Kamaitachi", "EnableDecomboBunshin");
        Toggle("The Wanderer's Minuet", "EnableDecomboWanderersMinuet");
        Toggle("Liturgy of the Bell", "EnableDecomboLiturgy");
        Toggle("Earthly Star", "EnableDecomboEarthlyStar");
        Toggle("Minor Arcana", "EnableDecomboMinorArcana");
        Toggle("Geirskogul", "EnableDecomboGeirskogul");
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

    private uint GetAdjustedActionIdDetour(ActionManager* actionManager, uint actionId)
    {
        var ret = _hook!.Original(actionManager, actionId);

        switch (actionId)
        {
            case Meditation when GetBool("EnableDecomboMeditation"):
                return actionId;
            case TheForbiddenChakra when GetBool("EnableDecomboMeditation"):
            case SteelPeak when GetBool("EnableDecomboMeditation"):
                return ret != Meditation ? ret : actionId;

            case Bunshin when GetBool("EnableDecomboBunshin"):
            case PhantomKamaitachi when GetBool("EnableDecomboBunshin"):
                return actionId;

            case TheWanderersMinuet when GetBool("EnableDecomboWanderersMinuet"):
                return actionId;

            case LiturgyOfTheBell when GetBool("EnableDecomboLiturgy"):
                return actionId;

            case EarthlyStar when GetBool("EnableDecomboEarthlyStar"):
                return actionId;

            case MinorArcana when GetBool("EnableDecomboMinorArcana"):
                return actionId;
            case LordOfCrowns when GetBool("EnableDecomboMinorArcana"):
            case LadyOfCrowns when GetBool("EnableDecomboMinorArcana"):
                var minorArcanaAdjustment = _hook.Original(actionManager, MinorArcana);
                return minorArcanaAdjustment != MinorArcana ? minorArcanaAdjustment : actionId;

            case Geirskogul when GetBool("EnableDecomboGeirskogul"):
                return actionId;

            default:
                return ret;
        }
    }

    private delegate uint GetAdjustedActionIdDelegate(ActionManager* actionManager, uint actionId);
}

/// <summary>Cancels a cast when its target is no longer a valid target for the action.</summary>
internal sealed unsafe class ReActionExAutoCastCancelTweak : ReActionExTweak
{
    public const string FeatureId = "AutoCastCancel";

    private const string CancelCastSignature = "48 83 EC 38 33 D2 C7 44 24 20 00 00 00 00 45 33 C9";

    private delegate* unmanaged<void> _cancelCast;
    private bool _canceledCast;

    public ReActionExAutoCastCancelTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Auto cast cancel";

    public override string Description =>
        "Cancels a cast when its target is no longer valid for the action.";

    protected override void OnEnable()
    {
        if (!Context.SigScanner.TryScanText(CancelCastSignature, out var address) || address == nint.Zero)
            throw new InvalidOperationException("ReActionEX: the cancel cast signature was not found in this game version.");

        _cancelCast = (delegate* unmanaged<void>)address;
        Track(Context.SubscribeFrameworkUpdate(Update));
    }

    protected override void OnDisable()
    {
        _cancelCast = null;
        _canceledCast = false;
    }

    private void Update()
    {
        if (_cancelCast == null)
            return;

        var actionManager = ReActionExCore.Manager;
        if (actionManager == null)
            return;

        if (_canceledCast && actionManager->CastActionType == 0)
        {
            _canceledCast = false;
            return;
        }

        if (_canceledCast || !CheckAction(actionManager->CastActionType, actionManager->CastActionId))
            return;

        // Resolve through the object table instead of the game's raw object-id function: the
        // native resolver crashed the client when the cast target was no longer loaded.
        var target = Context.ObjectTable.FirstOrDefault(obj =>
            obj.GameObjectId == actionManager->CastTargetId.Id);
        if (target is null || Core.CanUseActionOnGameObject(actionManager->CastActionId, (GameObject*)target.Address))
            return;

        _cancelCast();
        _canceledCast = true;
    }

    private bool CheckAction(ActionType actionType, uint actionId)
    {
        if (actionType != ActionType.Action)
            return false;

        return Core.ActionSheet.TryGetValue(actionId, out var action) && !action.TargetArea;
    }
}

/// <summary>Lets spell auto-attacks happen in combat (or always) by patching the target check.</summary>
internal sealed unsafe class ReActionExSpellAutoAttacksTweak : ReActionExTweak
{
    public const string FeatureId = "SpellAutoAttacks";

    private const string PatchSignature = "41 B0 01 44 0F B6 CA 41 0F B6 D0 E9 ?? ?? ?? ?? 41 B0 01";
    private static readonly byte[] PatchBytes =
    [
        0x41, 0xF6, 0x46, 0x3B, 0x04, 0x0F, 0x85, 0x79, 0x00, 0x00, 0x00, 0x90, 0x90, 0x90, 0x90, 0x90,
    ];

    private ReActionExAsmPatch? _patch;

    public ReActionExSpellAutoAttacksTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Spell auto-attacks";

    public override string Description =>
        "Allows auto-attacks to trigger while casting a spell, in combat or always.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _patch = CreatePatch("spell auto-attacks", PatchSignature, PatchBytes);
        Track(_patch);
        Track(Context.SubscribeFrameworkUpdate(Update));
    }

    protected override void OnDisable()
    {
        _patch?.Disable();
        _patch = null;
    }

    public override void DrawSettings()
    {
        var inCombatOnly = !GetBool("EnableSpellAutoAttacksOutOfCombat");
        if (ImGui.Checkbox("Always, also out of combat", ref inCombatOnly))
        {
            SetValue("EnableSpellAutoAttacksOutOfCombat", !inCombatOnly);
            SaveConfig();
        }
    }

    private void Update()
    {
        if (_patch == null)
            return;

        // The tweak itself is the master switch: it is only active while enabled.
        if (GetBool("EnableSpellAutoAttacksOutOfCombat"))
        {
            _patch.Enable();
            return;
        }

        var inCombat = Context.Condition[ConditionFlag.InCombat];
        if (_patch.IsEnabled != inCombat)
            _patch.Toggle(inCombat);
    }
}

// Source of these features:
// - Feature ids: AutoFocusTarget, AutoRefocusTarget
// - Plugin: ReActionEX
// - Original authors: UnknownX (ReAction), Taurenkey (ReActionEX)
// - Repository: https://github.com/Taurenkey/ReActionEX
// - Reviewed version: 1.0.1.2
// - Reviewed commit: 63582cf780112539e03a893e4477950137407b10
// - Upstream files: ReAction/Modules/AutoFocusTarget.cs, AutoRefocusTarget.cs, ReAction/Game.cs, PronounManager.cs
// - Adaptation: Vault Tweaks options using the Dalamud target manager and a slim local pronoun resolver.

using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Newtonsoft.Json.Linq;
using System;
using System.Globalization;
using System.Linq;

namespace AzusSecretVault.ReActionEx;

/// <summary>Keeps the focus target on a chosen pronoun while in combat.</summary>
internal sealed unsafe class ReActionExAutoFocusTargetTweak : ReActionExTweak
{
    public const string FeatureId = "AutoFocusTarget";

    private nint _lastFocusAddress;
    private nint _autoFocusAddress;

    public ReActionExAutoFocusTargetTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Auto focus target";

    public override string Description =>
        "Keeps the focus target on a chosen target while in combat.";

    public override bool HasSettings => true;

    protected override void OnEnable() => Track(Context.SubscribeFrameworkUpdate(Update));

    protected override void OnDisable()
    {
        _lastFocusAddress = 0;
        _autoFocusAddress = 0;
    }

    public override void DrawSettings()
    {
        var id = GetUInt("AutoFocusTargetID");
        var currentName = ReActionExPronouns.Entries.FirstOrDefault(entry => entry.Id == id).Name
            ?? (id == 0 ? "None" : id.ToString(CultureInfo.InvariantCulture));

        ImGui.SetNextItemWidth(260f);
        if (ImGui.BeginCombo("Focus target", currentName))
        {
            if (ImGui.Selectable("None", id == 0))
            {
                SetValue("AutoFocusTargetID", 0u);
                SaveConfig();
            }

            foreach (var entry in ReActionExPronouns.Entries)
            {
                if (!ImGui.Selectable(entry.Name, entry.Id == id))
                    continue;

                SetValue("AutoFocusTargetID", entry.Id);
                SaveConfig();
            }

            ImGui.EndCombo();
        }

        var outOfCombat = GetBool("EnableAutoFocusTargetOutOfCombat");
        if (ImGui.Checkbox("Also out of combat", ref outOfCombat))
        {
            SetValue("EnableAutoFocusTargetOutOfCombat", outOfCombat);
            SaveConfig();
        }
    }

    private void Update()
    {
        var desired = GetBool("EnableAutoFocusTargetOutOfCombat") || Context.Condition[ConditionFlag.InCombat]
            ? ReActionExPronouns.GetObjectById(Context, GetUInt("AutoFocusTargetID"))
            : null;

        if (desired == null)
        {
            if (_autoFocusAddress == 0)
                return;

            var current = Context.TargetManager.FocusTarget;
            if (current == null && FindObject(_lastFocusAddress) is { } restore)
                Context.TargetManager.FocusTarget = restore;

            _autoFocusAddress = 0;
            return;
        }

        var desiredAddress = (nint)desired;
        var focusAddress = Context.TargetManager.FocusTarget?.Address ?? 0;
        if (focusAddress == desiredAddress)
            return;

        if (focusAddress != 0 && focusAddress != _autoFocusAddress)
            _lastFocusAddress = focusAddress;

        if (FindObject(desiredAddress) is { } target)
            Context.TargetManager.FocusTarget = target;

        _autoFocusAddress = desiredAddress;
    }

    private IGameObject? FindObject(nint address)
        => address == 0 ? null : Context.ObjectTable.FirstOrDefault(obj => obj.Address == address);
}

/// <summary>Restores the focus target when it is lost inside a duty.</summary>
internal sealed unsafe class ReActionExAutoRefocusTargetTweak : ReActionExTweak
{
    public const string FeatureId = "AutoRefocusTarget";

    private nint _lastFocusAddress;

    public ReActionExAutoRefocusTargetTweak(ModuleContext context, ReActionExCore core, JObject config)
        : base(context, core, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Auto refocus target";

    public override string Description =>
        "Restores the focus target when it is lost inside a duty.";

    protected override void OnEnable() => Track(Context.SubscribeFrameworkUpdate(Update));

    protected override void OnDisable() => _lastFocusAddress = 0;

    private void Update()
    {
        var current = Context.TargetManager.FocusTarget;
        if (current != null)
        {
            _lastFocusAddress = current.Address;
            return;
        }

        if (!Context.Condition[ConditionFlag.BoundByDuty] || _lastFocusAddress == 0)
            return;

        var restore = Context.ObjectTable.FirstOrDefault(obj => obj.Address == _lastFocusAddress);
        if (restore != null)
            Context.TargetManager.FocusTarget = restore;
    }
}

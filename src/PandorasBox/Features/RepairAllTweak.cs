using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>
/// Replaces the Repair window's "Repair All" button with one that repairs every section,
/// regardless of which dropdown entry is selected.
/// </summary>
internal sealed unsafe class RepairAllTweak : TweakDefinition
{
    public const string FeatureId = "RepairAll";

    private readonly PandoraTaskQueue _tasks;

    private AtkResNode* _hiddenAnchor;
    private bool _repairing;

    public RepairAllTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
        _tasks = new PandoraTaskQueue(context.PluginLog);
    }

    public override string Id => FeatureId;

    public override string Name => "Replace Repair All";

    public override string Description =>
        "Replace the Repair All button with one that will repair all your equipment, regardless of which dropdown is selected.";

    protected override void OnEnable()
    {
        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
        Track(Context.SubscribeUiDraw(DrawOverlay));
        Track(Context.SubscribeAddonEvent(AddonEvent.PreFinalize, "Repair", OnRepairFinalize));
    }

    protected override void OnDisable()
    {
        _tasks.Abort();
        _repairing = false;
        RestoreAnchor();
    }

    private void OnFrameworkUpdate() => _tasks.Update();

    private void DrawOverlay()
    {
        var addon = PandoraNative.GetAddon<AddonRepair>(Context, "Repair");
        if (addon == null)
        {
            // The add-on was destroyed; its node pointers are no longer valid.
            _hiddenAnchor = null;
            return;
        }

        if (!addon->AtkUnitBase.IsVisible || !addon->AtkUnitBase.IsFullyLoaded())
        {
            RestoreAnchor();
            return;
        }

        AtkResNode* anchor = null;
        if (addon->RepairAllButton != null)
            anchor = &addon->RepairAllButton->AtkComponentBase.OwnerNode->AtkResNode;

        if (anchor == null)
            return;

        if (_hiddenAnchor == null)
        {
            anchor->ToggleVisibility(false);
            _hiddenAnchor = anchor;
        }

        var label = _repairing ? "Repairing. Click to abort." : "Repair All";
        if (PandoraAddonOverlay.DrawButton(Context, "RepairAll", &addon->AtkUnitBase, anchor, label, replaceAnchor: true))
            ToggleRepair();
    }

    private void RestoreAnchor()
    {
        if (_hiddenAnchor == null)
            return;

        _hiddenAnchor->ToggleVisibility(true);
        _hiddenAnchor = null;
    }

    private void OnRepairFinalize(AddonEvent type, AddonArgs args) => _hiddenAnchor = null;

    private void ToggleRepair()
    {
        if (_repairing)
        {
            _repairing = false;
            _tasks.Abort();
            return;
        }

        _repairing = true;
        for (var i = 0; i < 7; i++)
        {
            _tasks.EnqueueWithTimeout(RepairCurrentSection, 300);
            _tasks.EnqueueWithTimeout(ConfirmYesNo, 300);
            _tasks.Enqueue(SwitchSection);
        }

        _tasks.Enqueue(() =>
        {
            _repairing = false;
            return true;
        });
    }

    private bool? RepairCurrentSection()
    {
        var addon = PandoraNative.GetAddon<AddonRepair>(Context, "Repair");
        if (addon == null || !addon->AtkUnitBase.IsVisible || addon->RepairAllButton == null)
            return false;

        if (!addon->RepairAllButton->IsEnabled)
            return false;

        PandoraNative.ClickButton(addon->RepairAllButton, &addon->AtkUnitBase);
        return true;
    }

    private bool? ConfirmYesNo()
    {
        if (Context.Condition[ConditionFlag.Occupied39])
            return false;

        var addon = PandoraNative.GetAddon<AddonSelectYesno>(Context, "SelectYesno");
        if (addon == null || !addon->AtkUnitBase.IsVisible || addon->YesButton == null)
            return false;

        if (!addon->YesButton->IsEnabled)
            return false;

        PandoraNative.ClickButton(addon->YesButton, &addon->AtkUnitBase);
        return true;
    }

    private bool? SwitchSection()
    {
        if (Context.Condition[ConditionFlag.Occupied39])
            return false;

        var addon = PandoraNative.GetAddon<AddonRepair>(Context, "Repair");
        if (addon == null || !addon->AtkUnitBase.IsVisible)
            return false;

        var forward = addon->AtkUnitBase.GetNodeById(14);
        var forwardButton = forward != null ? forward->GetAsAtkComponentButton() : null;
        if (forwardButton == null || !forwardButton->IsEnabled)
            return false;

        PandoraNative.ClickButton(forwardButton, &addon->AtkUnitBase);
        return true;
    }
}

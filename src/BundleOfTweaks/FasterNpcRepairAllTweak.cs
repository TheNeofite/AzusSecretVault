using AzusSecretVault.Core;
using Dalamud.Game.Addon.Events;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// Replaces the "Repair All" button of the NPC repair window with a direct repair command
/// for every inventory, skipping the per-item progress window. Port of the upstream
/// Faster Npc Repair All tweak.
/// </summary>
internal sealed unsafe class FasterNpcRepairAllTweak : BundleTweak
{
    public const string FeatureId = "FasterRepairAll";

    private const uint CustomEventParam = 0x43425400;

    // GameMain.ExecuteCommand ids from the client's command table.
    private const int RepairAllItemsNpc = 1601;
    private const int RepairEquippedItemsNpc = 1602;

    private static readonly int[] RepairCategories = [0, 1, 2, 3, 4, 5];

    public FasterNpcRepairAllTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Faster NPC Repair All";

    public override string Description => "Instantly repair all inventories when repairing at an NPC.";

    protected override void OnEnable()
    {
        OnAddon(AddonEvent.PostSetup, "Repair", AddEvent);
        OnAddon(AddonEvent.PreReceiveEvent, "Repair", HandleEvent);
    }

    protected override void OnDisable()
    {
    }

    private void AddEvent(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon is null)
            return;

        var node = addon->GetNodeById(12);
        if (node is null)
            return;

        node->AddEvent(AtkEventType.ButtonClick, CustomEventParam, &addon->AtkEventListener, null, false);
    }

    private void HandleEvent(AddonEvent type, AddonArgs args)
    {
        if (args is not AddonReceiveEventArgs receiveArgs || AgentRepair.Instance()->IsSelfRepairOpen)
            return;

        if (receiveArgs is { AtkEventType: AddonEventType.ButtonClick, EventParam: 5 })
        {
            receiveArgs.AtkEventType = 0;
            receiveArgs.EventParam = 0;
        }

        if (receiveArgs is { AtkEventType: AddonEventType.ButtonClick, EventParam: (int)CustomEventParam })
        {
            receiveArgs.AtkEventType = 0;
            receiveArgs.EventParam = 0;
            RepairAll();
        }
    }

    private static void RepairAll()
    {
        if (AgentRepair.Instance()->IsSelfRepairOpen)
            return;

        GameMain.ExecuteCommand(RepairEquippedItemsNpc, (int)InventoryType.EquippedItems);
        foreach (var category in RepairCategories)
            GameMain.ExecuteCommand(RepairAllItemsNpc, category);
    }
}

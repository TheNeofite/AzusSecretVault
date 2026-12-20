using AzusSecretVault.Core;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// Merges incomplete item stacks when the inventory is opened, like the upstream
/// Auto Merge tweak.
/// </summary>
internal sealed unsafe class AutoMergeTweak : BundleTweak
{
    public const string FeatureId = "AutoMerge";

    private static readonly InventoryType[] Bags =
    [
        InventoryType.Inventory1,
        InventoryType.Inventory2,
        InventoryType.Inventory3,
        InventoryType.Inventory4,
        InventoryType.KeyItems,
    ];

    private static readonly string[] AddonNames =
    [
        "InventoryExpansion",
        "InventoryLarge",
        "Inventory",
        "AetherBags_MainBags",
    ];

    private readonly List<(InventoryType SourceContainer, ushort SourceSlot, InventoryType TargetContainer, ushort TargetSlot)> _mergeTargets = [];

    public AutoMergeTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Auto Merge";

    public override string Description => "Merge incomplete stacks upon opening your inventory.";

    protected override void OnEnable()
    {
        foreach (var addonName in AddonNames)
            OnAddon(AddonEvent.PostShow, addonName, OnSetup);
    }

    protected override void OnDisable() => _mergeTargets.Clear();

    private void OnSetup(AddonEvent type, AddonArgs args)
    {
        _mergeTargets.Clear();

        if (!Context.IsLoggedIn)
            return;

        var player = Context.ObjectTable.LocalPlayer;
        if (player is null || IsPlayerBusy)
            return;

        var conditions = FFXIVClientStructs.FFXIV.Client.Game.Conditions.Instance();
        if (conditions is null || !conditions->HasPermission(134))
            return;

        var manager = InventoryManager.Instance();
        if (manager is null)
            return;

        var itemSheet = Context.DataManager.GetExcelSheet<Item>();
        var groups = new Dictionary<(uint ItemId, bool HighQuality), (InventoryType Container, ushort Slot, int Quantity)>();

        foreach (var containerType in Bags)
        {
            var container = manager->GetInventoryContainer(containerType);
            if (container is null)
                continue;

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = container->GetInventorySlot(slot);
                if (item is null || item->ItemId == 0 || item->IsCollectable())
                    continue;

                if (!itemSheet.TryGetRow(item->ItemId, out var row) || row.StackSize <= 1)
                    continue;

                if (item->Quantity >= row.StackSize)
                    continue;

                var key = (item->ItemId, item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality));
                if (groups.TryGetValue(key, out var first))
                {
                    _mergeTargets.Add((containerType, (ushort)slot, first.Container, first.Slot));
                    groups[key] = (first.Container, first.Slot, first.Quantity + item->Quantity);
                }
                else
                {
                    groups[key] = (containerType, (ushort)slot, item->Quantity);
                }
            }
        }

        foreach (var move in _mergeTargets)
        {
            manager->MoveItemSlot(
                move.SourceContainer,
                move.SourceSlot,
                move.TargetContainer,
                move.TargetSlot,
                true);
        }
    }
}

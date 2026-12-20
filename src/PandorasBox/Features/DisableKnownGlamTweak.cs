using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Greys out glamour items that are already in the dresser when creating glamours.</summary>
internal sealed unsafe class DisableKnownGlamTweak : TweakDefinition
{
    public const string FeatureId = "DisableKnownGlam";

    private HashSet<uint>? _outfitPieces;

    public DisableKnownGlamTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Disable Known Glamours in Glamour Creation";

    public override string Description =>
        "Disables items from being transferred to the glamour dresser if it already exists in it.";

    // Every item that is a piece of a glamour-ready outfit set. Row 0 is a junk row, so it's skipped.
    private HashSet<uint> OutfitPieces => _outfitPieces ??= Context.DataManager.GetExcelSheet<MirageStoreSetItem>()
        .Where(x => x.RowId != 0)
        .SelectMany(x => x.Items)
        .Select(x => x.RowId)
        .Where(x => x != 0)
        .ToHashSet();

    protected override void OnEnable()
    {
        Track(Context.SubscribeAddonEvent(AddonEvent.PostDraw, "MiragePrismPrismBoxCrystallize", DisableGlams));
        Track(Context.SubscribeAddonEvent(AddonEvent.PostRefresh, "MiragePrismPrismBoxCrystallize", ReenableNodes));
    }

    protected override void OnDisable()
    {
        _outfitPieces = null;
    }

    private void ReenableNodes(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null)
            return;

        var listNode = addon->GetNodeById(11);
        if (listNode == null)
            return;

        var list = listNode->GetAsAtkComponentTreeList();
        if (list == null)
            return;

        for (var i = 0; i <= 32; i++)
        {
#pragma warning disable CA1031 // The list can be torn down while it is being refreshed.
            try
            {
                var renderer = list->GetItemRenderer(i);
                if (renderer == null)
                    continue;

                renderer->GetAtkResNode()->ToggleVisibility(true);
                renderer->AtkComponentButton.SetEnabledState(true);
            }
            catch (Exception)
            {
            }
#pragma warning restore CA1031
        }
    }

    private void DisableGlams(AddonEvent type, AddonArgs args)
    {
#pragma warning disable CA1031 // A missing list entry must never break the game's glamour window.
        try
        {
            var addon = (AtkUnitBase*)args.Addon.Address;
            if (addon == null)
                return;

            var agent = AgentMiragePrismPrismBox.Instance();
            if (agent == null || agent->Data == null)
                return;

            var listNode = addon->GetNodeById(11);
            if (listNode == null)
                return;

            var list = listNode->GetAsAtkComponentTreeList();
            if (list == null)
                return;

            var prismList = agent->Data->PrismBoxItems.ToArray();
            var catalystList = agent->Data->CrystallizeItems.ToArray()
                .Where(x => x.ItemId > 0)
                .Select(x => x.ItemId > 1_000_000 ? x.ItemId - 1_000_000 : x.ItemId)
                .Take(agent->Data->CrystallizeItemCount);

            foreach (var catalystItemId in catalystList)
            {
                if (catalystItemId == 0)
                    continue;

                var item = Context.DataManager.GetExcelSheet<Item>().GetRow(catalystItemId);
                var isOutfit = OutfitPieces.Contains(catalystItemId);
                for (var p = 0; p <= 32; p++)
                {
#pragma warning disable CA1031 // The list can be torn down while it is being drawn.
                    try
                    {
                        var renderer = list->GetItemRenderer(p);
                        if (renderer == null || renderer->ButtonTextNode == null)
                            continue;

                        var itemName = item.Name.ExtractText();
                        var nodeText = renderer->ButtonTextNode->NodeText.ExtractText()
                            .Replace("\uE03C", string.Empty, StringComparison.Ordinal)
                            .Trim();
                        if (!string.Equals(nodeText, itemName, StringComparison.Ordinal))
                            continue;

                        var outfitsWithItem = Context.DataManager.GetExcelSheet<MirageStoreSetItem>()
                            .Where(x => x.Items.Any(y => y.RowId == item.RowId));
                        var manager = MirageManager.Instance();
                        if (manager == null)
                            continue;

                        var allOutfitsCompleted = outfitsWithItem.All(outfit =>
                        {
                            var outfitIndex = manager->PrismBoxItemIds.IndexOf(outfit.RowId);
                            if (outfitIndex == -1)
                                return false;

                            var index = -1;
                            var position = 0;
                            foreach (var piece in outfit.Items)
                            {
                                if (piece.RowId == item.RowId)
                                {
                                    index = position;
                                    break;
                                }

                                position++;
                            }

                            return index >= 0 && manager->IsSetSlotUnlocked((uint)outfitIndex, index);
                        });

                        var hasInDresser = prismList.Any(x => x.ItemId == catalystItemId) && allOutfitsCompleted;
                        if (!hasInDresser)
                            continue;

                        var buttonNode = renderer->GetNodeById(4);
                        renderer->GetAtkResNode()->ToggleVisibility(false);
                        renderer->AtkComponentButton.SetEnabledState(false);
                        if (buttonNode != null && isOutfit)
                            buttonNode->ToggleVisibility(false);

                        break;
                    }
                    catch (Exception)
                    {
                    }
#pragma warning restore CA1031
                }
            }
        }
#pragma warning disable CA1031 // A missing list entry must never break the game's glamour window.
        catch (Exception ex)
        {
            Context.PluginLog.Debug(ex, "DisableKnownGlam: could not process the glamour window.");
        }
#pragma warning restore CA1031
    }
}

internal static class MirageExtension
{
    extension(MirageStoreSetItem row)
    {
        public RowRef<Item> Set => new(row.ExcelPage.Module, row.RowId, row.ExcelPage.Language);

        public unsafe Collection<RowRef<Item>> Items =>
            new(row.ExcelPage, parentOffset: row.RowOffset, offset: row.RowOffset, &ItemCtor, size: 11);
    }

    private static RowRef<Item> ItemCtor(ExcelPage page, uint parentOffset, uint offset, uint i)
        => new(page.Module, page.ReadUInt32(offset + i * 4), page.Language);
}

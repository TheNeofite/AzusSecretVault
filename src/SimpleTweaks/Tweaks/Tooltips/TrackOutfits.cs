using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SeStringBuilder = Lumina.Text.SeStringBuilder;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Shows in an item tooltip whether the item belongs to an owned glamour outfit.</summary>
/// <remarks>
/// This port contains the small part of the upstream tooltip pipeline the tweak needs: the
/// hovered-item hook, the item-tooltip generation hook and the item-unlock hook. The clickable
/// link marker is omitted because it has no action and the text itself is unchanged.
/// </remarks>
internal sealed unsafe class TrackOutfits : SimpleTweak
{
    private const int ItemDescriptionField = 13;

    private Hook<ItemHoveredDelegate>? _itemHoveredHook;
    private Hook<GenerateItemTooltipDelegate>? _generateItemTooltipHook;
    private Hook<IsItemActionUnlockedDelegate>? _isItemActionUnlockedHook;

    private InventoryItem _hoveredItem;
    private List<OwnedOutfit> _ownedOutfits = [];
    private DateTime _ownedOutfitsLastUpdate = DateTime.MinValue;

    public TrackOutfits(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "TooltipTweaks@TrackOutfits";

    public override string Name => "Track Outfits";

    public override string Description => "Shows whether or not you've made an outfit out of the hovered item.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _itemHoveredHook = AddHook<ItemHoveredDelegate>(
            "E8 ?? ?? ?? ?? 84 C0 0F 84 ?? ?? ?? ?? 48 89 9C 24 ?? ?? ?? ?? 4C 89 A4 24",
            ItemHoveredDetour);

        _generateItemTooltipHook = AddHook<GenerateItemTooltipDelegate>(
            "48 89 5C 24 ?? 55 56 57 41 54 41 55 41 56 41 57 48 83 EC ?? 48 8B 42 ?? 4C 8B EA",
            GenerateItemTooltipDetour);

        _isItemActionUnlockedHook = AddHook<IsItemActionUnlockedDelegate>(
            UIState.Addresses.IsItemActionUnlocked.Value,
            IsItemActionUnlockedDetour);
    }

    protected override void OnDisable()
    {
        _ownedOutfits = [];
        _ownedOutfitsLastUpdate = DateTime.MinValue;
    }

    public override void DrawSettings()
    {
        var ignoreQuality = GetBool("IgnoreQuality", true);
        if (ImGui.Checkbox(
                "Mark HQ items as obtained if their NQ variant is obtained, or vice versa##trackOutfitsIgnoreQuality",
                ref ignoreQuality))
        {
            SetValue("IgnoreQuality", ignoreQuality);
            SaveConfig();
        }
    }

    private bool ItemHoveredDetour(
        AgentItemDetail* agentItemDetail,
        InventoryItem** item,
        InventoryType* inventoryType,
        short* slotId,
        uint a5,
        uint slotIdInt,
        InventoryItem* hoveredItem)
    {
        var returnValue = _itemHoveredHook!.Original(
            agentItemDetail, item, inventoryType, slotId, a5, slotIdInt, hoveredItem);
        if (hoveredItem is not null)
        {
#pragma warning disable CA1031
            try
            {
                _hoveredItem = *hoveredItem;
            }
            catch
            {
                _hoveredItem = default;
            }
#pragma warning restore CA1031
        }
        else
        {
            _hoveredItem = default;
        }
        return returnValue;
    }

    private void GenerateItemTooltipDetour(
        AddonItemDetail* addonItemDetail,
        NumberArrayData* numberArrayData,
        StringArrayData* stringArrayData)
    {
        try
        {
            OnGenerateItemTooltip(stringArrayData);
        }
#pragma warning disable CA1031 // A tooltip helper must never break the game's tooltip.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "Simple Tweaks: outfit tooltip failed.");
        }
#pragma warning restore CA1031

        _generateItemTooltipHook!.Original(addonItemDetail, numberArrayData, stringArrayData);
    }

    private long IsItemActionUnlockedDetour(UIState* uiState, void* item)
    {
        if (_hoveredItem.ItemId == 0)
            return _isItemActionUnlockedHook!.Original(uiState, item);

        var baseItem = GetBaseItem(_hoveredItem.ItemId, _hoveredItem.Flags);
        if (GetOutfits(baseItem.ItemId) is { Length: > 0 } outfits)
        {
            var ignoreQuality = GetBool("IgnoreQuality", true);
            foreach (var outfit in outfits)
            {
                if (!GetOwnedOutfits().Any(owned =>
                        owned.SetId == outfit
                        && (ignoreQuality || owned.IsHq == baseItem.IsHq)
                        && owned.OwnedItems.Contains(baseItem.ItemId)))
                    return 2;
            }

            return 1;
        }

        return _isItemActionUnlockedHook!.Original(uiState, item);
    }

    private void OnGenerateItemTooltip(StringArrayData* stringArrayData)
    {
        if (_hoveredItem.ItemId == 0)
            return;

        if (_hoveredItem.ItemId >= 2000000)
            return;

        var baseItem = GetBaseItem(_hoveredItem.ItemId, _hoveredItem.Flags);
        if (GetOutfits(baseItem.ItemId) is not { Length: > 0 } outfits)
            return;

        if (!TryGetTooltipString(stringArrayData, ItemDescriptionField, out var originalDescription))
            return;

        var ignoreQuality = GetBool("IgnoreQuality", true);
        var builder = new SeStringBuilder()
            .Append(originalDescription)
            .AppendNewLine()
            .Append("Outfits");

        var ownedOutfits = GetOwnedOutfits();
        var itemSheet = Context.DataManager.GetExcelSheet<Item>();
        foreach (var outfit in outfits)
        {
            var owned = ownedOutfits.Where(candidate =>
                candidate.SetId == outfit && (ignoreQuality || candidate.IsHq == baseItem.IsHq));
            var isOutfitOwned = owned.Any(candidate => candidate.OwnedItems.Contains(baseItem.ItemId));
            var isOwnedInAnotherQuality = !ignoreQuality
                && ownedOutfits.Any(candidate => candidate.SetId == outfit && candidate.OwnedItems.Contains(baseItem.ItemId));
            var outfitName = itemSheet.GetRowOrDefault(outfit)?.Name.ExtractText() ?? outfit.ToString(CultureInfo.InvariantCulture);

            builder
                .PushColorType(isOutfitOwned ? 45U : isOwnedInAnotherQuality ? 26U : 14U)
                .Append("    " + outfitName + " (Acquired: "
                                      + (isOutfitOwned
                                          ? "Yes"
                                          : isOwnedInAnotherQuality
                                              ? "As " + (baseItem.IsHq ? "NQ" : "HQ")
                                              : "No")
                                      + ")")
                .PopColorType();
        }

        SetTooltipString(stringArrayData, ItemDescriptionField, builder.GetViewAsSpan());
    }

    private List<OwnedOutfit> GetOwnedOutfits()
    {
        var agentMirage = AgentMiragePrismPrismBox.Instance();
        var cacheTime = agentMirage is not null && agentMirage->IsAgentActive() ? 1 : 30;
        if (DateTime.Now - _ownedOutfitsLastUpdate < TimeSpan.FromSeconds(cacheTime))
            return _ownedOutfits;

        _ownedOutfitsLastUpdate = DateTime.Now;
        var agent = ItemFinderModule.Instance();
        var result = new List<OwnedOutfit>();
        if (agent is null)
            return _ownedOutfits = result;

        var itemIds = agent->GlamourDresserItemIds;
        var unlockBits = agent->GlamourDresserItemSetUnlockBits;
        var mirageManager = MirageManager.Instance();
        var setSheet = Context.DataManager.GetExcelSheet<MirageStoreSetItem>();

        if (itemIds.Length == 0 || unlockBits.Length == 0)
            return _ownedOutfits = result;

        for (ushort i = 0; i < itemIds.Length && i < unlockBits.Length; i++)
        {
            var rawItemId = itemIds[i];
            var itemId = rawItemId % 1000000;
            if (itemId == 0)
                continue;

            var row = setSheet.GetRowOrDefault(itemId);
            if (row is null)
                continue;

            var ownedItems = new HashSet<uint>();
            var missingItems = new HashSet<uint>();
            var bits = unlockBits[i];
            for (var j = 0; j < 11; j++)
            {
                RowRef<Item>? slot = j switch
                {
                    0 => row.Value.MainHand,
                    1 => row.Value.OffHand,
                    2 => row.Value.Head,
                    3 => row.Value.Body,
                    4 => row.Value.Hands,
                    5 => row.Value.Legs,
                    6 => row.Value.Feet,
                    7 => row.Value.Earrings,
                    8 => row.Value.Necklace,
                    9 => row.Value.Bracelets,
                    10 => row.Value.Ring,
                    _ => null,
                };

                if (slot is null || slot.Value.RowId == 0)
                    continue;

                if (mirageManager is not null && mirageManager->PrismBoxLoaded)
                {
                    if (mirageManager->IsSetSlotUnlocked(i, j))
                        ownedItems.Add(slot.Value.RowId);
                    else
                        missingItems.Add(slot.Value.RowId);
                }
                else
                {
                    if (((bits >> j) & 1) == 0)
                        ownedItems.Add(slot.Value.RowId);
                    else
                        missingItems.Add(slot.Value.RowId);
                }
            }

            result.Add(new OwnedOutfit(itemId, rawItemId >= 1000000, ownedItems, missingItems));
        }

        return _ownedOutfits = result;
    }

    private uint[] GetOutfits(uint itemId)
    {
        var sheet = Context.DataManager.GetExcelSheet<MirageStoreSetItemLookup>();
        return sheet
            .Where(row => row.RowId == itemId)
            .SelectMany(row => row.Item.Where(item => item.Value.RowId != 0))
            .Select(item => item.Value.RowId)
            .ToArray();
    }

    private static (uint ItemId, bool IsHq) GetBaseItem(uint itemId, InventoryItem.ItemFlags flags)
        => (itemId % 1000000, flags.HasFlag(InventoryItem.ItemFlags.HighQuality));

    private static bool TryGetTooltipString(StringArrayData* stringArrayData, int field, out ReadOnlySeStringSpan value)
    {
        value = default;
        if (stringArrayData->Span.Length <= field)
            return false;

        var address = stringArrayData->Span[field];
        if (!address.HasValue)
            return false;

        value = new ReadOnlySeStringSpan(address.AsSpan());
        return true;
    }

    private static void SetTooltipString(StringArrayData* stringArrayData, int field, ReadOnlySpan<byte> value)
        => stringArrayData->SetValue(field, value, false);

    private sealed record OwnedOutfit(uint SetId, bool IsHq, HashSet<uint> OwnedItems, HashSet<uint> MissingItems);

    private delegate bool ItemHoveredDelegate(
        AgentItemDetail* agentItemDetail,
        InventoryItem** item,
        InventoryType* inventoryType,
        short* slotId,
        uint a5,
        uint slotIdInt,
        InventoryItem* hoveredItem);

    private delegate void GenerateItemTooltipDelegate(
        AddonItemDetail* addonItemDetail,
        NumberArrayData* numberArrayData,
        StringArrayData* stringArrayData);

    private delegate long IsItemActionUnlockedDelegate(UIState* uiState, void* item);
}

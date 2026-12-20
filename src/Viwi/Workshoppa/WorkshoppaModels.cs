using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.Viwi.Workshoppa;

/// <summary>The steps of the workshop crafting automation.</summary>
internal enum WorkshoppaStage
{
    TakeItemFromQueue,
    TargetFabricationStation,

    OpenCraftingLog,
    SelectCraftCategory,
    SelectCraft,
    ConfirmCraft,

    SelectCraftBranch,
    ContributeMaterials,
    MergeStacks,
    OpenRequestItemWindow,
    OpenRequestItemSelect,
    ConfirmRequestItemWindow,
    ConfirmMaterialDelivery,

    ConfirmCollectProduct,
    CloseDeliveryMenu,
    DiscontinueProject,

    RequestStop,
    Stopped,
}

/// <summary>One material row of the material delivery add-on.</summary>
internal sealed class CraftItem
{
    public uint ItemId { get; set; }
    public uint IconId { get; set; }
    public string? ItemName { get; set; }
    public int CrafterIconId { get; set; }
    public uint ItemCountPerStep { get; set; }
    public uint ItemCountNQ { get; set; }
    public uint ItemCountHQ { get; set; }
    public uint Experience { get; set; }
    public uint StepsComplete { get; set; }
    public uint StepsTotal { get; set; }
    public bool Finished { get; set; }
    public uint CrafterMinimumLevel { get; set; }

    public uint QuantityComplete => StepsComplete * ItemCountPerStep;
}

/// <summary>The parsed state of the material delivery add-on for one workshop project.</summary>
internal sealed class CraftState
{
    public required uint ResultItem { get; init; }
    public required uint StepsComplete { get; init; }
    public required uint StepsTotal { get; init; }
    public required IReadOnlyList<CraftItem> Items { get; init; }

    public bool IsPhaseComplete() => Items.All(x => x.Finished || x.StepsComplete == x.StepsTotal);
}

/// <summary>A material in the resolved recipe tree.</summary>
internal class Ingredient
{
    public required uint ItemId { get; init; }
    public uint IconId { get; init; }
    public required string Name { get; init; }
    public required int TotalQuantity { get; set; }
    public required EType Type { get; init; }

    public enum EType
    {
        Craftable,
        Gatherable,
        Other,
        ShopItem,
    }
}

internal enum WorkshopCraftCategory
{
    AetherialWheels = 0,
    AirshipsSubmersibles = 1,
    Housing = 2,
}

internal sealed class WorkshopCraftItem
{
    public required uint ItemId { get; init; }
    public required string Name { get; init; }
    public required ushort IconId { get; init; }
    public required int SetQuantity { get; init; }
    public required int SetsRequired { get; init; }
    public int TotalQuantity => SetQuantity * SetsRequired;
}

internal sealed class WorkshopCraftPhase
{
    public required string Name { get; init; }
    public required IReadOnlyList<WorkshopCraftItem> Items { get; init; }
}

internal sealed class WorkshopCraft
{
    public required uint WorkshopItemId { get; init; }
    public required uint ResultItem { get; init; }
    public required string Name { get; init; }
    public required ushort IconId { get; init; }
    public required WorkshopCraftCategory Category { get; init; }
    public required uint Type { get; init; }
    public required IReadOnlyList<WorkshopCraftPhase> Phases { get; init; }
}

// ---------------------------------------------------------------------------------------------
// Persisted queue state. These objects are stored as JSON inside the tweak settings object.
// ---------------------------------------------------------------------------------------------

internal sealed class QueuedItem
{
    public uint WorkshopItemId { get; set; }
    public int Quantity { get; set; }
}

internal sealed class PhaseItem
{
    public uint ItemId { get; set; }
    public uint QuantityComplete { get; set; }
}

internal sealed class CurrentItem
{
    public uint WorkshopItemId { get; set; }
    public bool StartedCrafting { get; set; }
    public uint PhasesComplete { get; set; }
    public List<PhaseItem> ContributedItemsInCurrentPhase { get; set; } = [];

    public bool UpdateFromCraftState(CraftState craftState)
    {
        var changed = false;
        if (PhasesComplete != craftState.StepsComplete)
        {
            PhasesComplete = craftState.StepsComplete;
            changed = true;
        }

        if (ContributedItemsInCurrentPhase.Count != craftState.Items.Count)
        {
            ContributedItemsInCurrentPhase = craftState.Items.Select(x => new PhaseItem
            {
                ItemId = x.ItemId,
                QuantityComplete = x.QuantityComplete,
            }).ToList();
            changed = true;
        }
        else
        {
            for (var i = 0; i < ContributedItemsInCurrentPhase.Count; ++i)
            {
                var contributedItem = ContributedItemsInCurrentPhase[i];
                var craftItem = craftState.Items[i];
                if (contributedItem.ItemId != craftItem.ItemId)
                {
                    contributedItem.ItemId = craftItem.ItemId;
                    changed = true;
                }

                if (contributedItem.QuantityComplete != craftItem.QuantityComplete)
                {
                    contributedItem.QuantityComplete = craftItem.QuantityComplete;
                    changed = true;
                }
            }
        }

        return changed;
    }
}

internal sealed class Preset
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public List<QueuedItem> ItemQueue { get; set; } = [];
}

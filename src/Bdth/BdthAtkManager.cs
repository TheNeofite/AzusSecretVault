using AzusSecretVault.Core;
using Dalamud.Game.NativeWrapper;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;

namespace AzusSecretVault.Bdth;

/// <summary>
/// Instance-owned counterpart of BDTHPlugin's AtkManager. It shows or hides the in-game
/// furnishing list and inventory add-ons without keeping stale add-on pointers.
/// </summary>
internal sealed unsafe class BdthAtkManager
{
    private enum InventoryType
    {
        Base,
        Large,
        Expanded,
    }

    private static readonly (string Name, int Index)[] BaseInventoryAddons =
    [
        ("Inventory", 1),
        ("InventoryGrid", 1),
        ("InventoryGridCrystal", 1),
    ];

    private static readonly (string Name, int Index)[] LargeInventoryAddons =
    [
        ("InventoryLarge", 1),
        ("InventoryGrid0", 1),
        ("InventoryGrid1", 1),
        ("InventoryEventGrid0", 1),
        ("InventoryEventGrid1", 1),
        ("InventoryEventGrid2", 1),
        ("InventoryCrystalGrid", 1),
    ];

    private static readonly (string Name, int Index)[] ExpandedInventoryAddons =
    [
        ("InventoryExpansion", 1),
        ("InventoryGrid0E", 1),
        ("InventoryGrid1E", 1),
        ("InventoryGrid2E", 1),
        ("InventoryGrid3E", 1),
        ("InventoryEventGrid0E", 1),
        ("InventoryEventGrid1E", 1),
        ("InventoryEventGrid2E", 1),
        ("InventoryCrystalGrid", 2),
    ];

    private readonly ModuleContext _context;
    private InventoryType _inventoryType = InventoryType.Base;

    public BdthAtkManager(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    public AtkUnitBasePtr HousingGoods => GetAddon("HousingGoods", 1);

    private AtkUnitBasePtr Inventory => GetAddon("Inventory", 1);

    private AtkUnitBasePtr InventoryLarge => GetAddon("InventoryLarge", 1);

    private AtkUnitBasePtr InventoryExpansion => GetAddon("InventoryExpansion", 1);

    public bool HousingGoodsVisible
    {
        get
        {
            var housingGoods = HousingGoods;
            return housingGoods != null && housingGoods.IsVisible;
        }
    }

    public bool InventoryVisible
    {
        get
        {
            var expansion = InventoryExpansion;
            var large = InventoryLarge;
            var basic = Inventory;

            return (expansion != null && expansion.IsVisible)
                || (large != null && large.IsVisible)
                || (basic != null && basic.IsVisible);
        }
    }

    public void ShowFurnishingList(bool visible)
    {
        try
        {
            var housingGoods = HousingGoods;
            if (housingGoods != null)
                SetVisible(housingGoods, visible);
        }
#pragma warning disable CA1031 // A broken UI add-on must not interrupt the module lifecycle.
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "BDTH could not change the furnishing list visibility.");
        }
#pragma warning restore CA1031
    }

    public void ShowInventory(bool visible)
    {
        try
        {
            var expansion = InventoryExpansion;
            var large = InventoryLarge;
            var basic = Inventory;

            if (expansion == null && large == null && basic == null)
                return;

            // Determine which inventory is open assuming it's visible. If none is currently
            // visible, reuse the last known layout so hiding also reaches the grid add-ons.
            if (expansion != null && expansion.IsVisible)
                _inventoryType = InventoryType.Expanded;
            else if (large != null && large.IsVisible)
                _inventoryType = InventoryType.Large;
            else if (basic != null && basic.IsVisible)
                _inventoryType = InventoryType.Base;

            foreach (var (name, index) in GetInventoryAddons(_inventoryType))
            {
                var addon = GetAddon(name, index);
                if (addon != null)
                    SetVisible(addon, visible);
            }
        }
#pragma warning disable CA1031 // A broken UI add-on must not interrupt the module lifecycle.
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "BDTH could not change the inventory visibility.");
        }
#pragma warning restore CA1031
    }

    public void RestoreVisibility()
    {
        // Match the original plugin: only the in-game furnishing list is restored on unload.
        // Restoring the inventory this way could reopen it even when the player closed it.
        ShowFurnishingList(true);
    }

    private AtkUnitBasePtr GetAddon(string name, int index)
    {
        try
        {
            return _context.GameGui.GetAddonByName(name, index);
        }
#pragma warning disable CA1031 // Add-on lookups must never throw into a frame callback.
        catch (Exception)
        {
            return default;
        }
#pragma warning restore CA1031
    }

    private static (string Name, int Index)[] GetInventoryAddons(InventoryType type)
        => type switch
        {
            InventoryType.Expanded => ExpandedInventoryAddons,
            InventoryType.Large => LargeInventoryAddons,
            _ => BaseInventoryAddons,
        };

    private static void SetVisible(AtkUnitBasePtr pointer, bool visible)
    {
        if (pointer == null || pointer.Address == nint.Zero)
            return;

        ((AtkUnitBase*)pointer.Address)->IsVisible = visible;
    }
}

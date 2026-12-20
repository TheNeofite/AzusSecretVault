using AzusSecretVault.Core;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.Bdth;

/// <summary>Looks up housing item names and icons from the game's Excel sheets.</summary>
internal sealed class BdthFurnishingCatalog
{
    private readonly Dictionary<uint, HousingFurniture> _furniture;
    private readonly Dictionary<uint, HousingYardObject> _yardObjects;

    private BdthFurnishingCatalog(
        Dictionary<uint, HousingFurniture> furniture,
        Dictionary<uint, HousingYardObject> yardObjects)
    {
        _furniture = furniture;
        _yardObjects = yardObjects;
    }

    public static BdthFurnishingCatalog Load(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var furnitureSheet = context.DataManager.GetExcelSheet<HousingFurniture>()
            ?? throw new InvalidOperationException("The HousingFurniture Excel sheet is unavailable.");
        var yardSheet = context.DataManager.GetExcelSheet<HousingYardObject>()
            ?? throw new InvalidOperationException("The HousingYardObject Excel sheet is unavailable.");

        return new BdthFurnishingCatalog(
            furnitureSheet.ToDictionary(row => row.RowId, row => row),
            yardSheet.ToDictionary(row => row.RowId, row => row));
    }

    public bool TryGetFurnishing(uint id, out HousingFurniture furniture)
        => _furniture.TryGetValue(id, out furniture);

    public bool TryGetYardObject(uint id, out HousingYardObject yardObject)
        => _yardObjects.TryGetValue(id, out yardObject);
}

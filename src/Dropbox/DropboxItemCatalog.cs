using AzusSecretVault.Core;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace AzusSecretVault.Dropbox;

/// <summary>Excel-backed item names, icons and the set of tradeable items.</summary>
internal sealed class DropboxItemCatalog
{
    private readonly ModuleContext _context;
    private HashSet<uint>? _tradeableItems;

    public DropboxItemCatalog(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    public bool IsTradeable(uint itemId)
    {
        _tradeableItems ??= BuildTradeableItems();
        return _tradeableItems.Contains(itemId);
    }

    public string GetItemName(uint itemId, bool hq = false)
    {
        var sheet = GetItemSheet();
        if (sheet.TryGetRow(itemId, out var item))
            return hq ? $"{item.Name}{(char)0xE03C}" : item.Name.ToString();

        return $"Item #{itemId.ToString(CultureInfo.InvariantCulture)}";
    }

    public ushort GetItemIcon(uint itemId)
    {
        var sheet = GetItemSheet();
        return sheet.TryGetRow(itemId, out var item) ? item.Icon : (ushort)0;
    }

    /// <summary>Formats a player like the original ECommons <c>Sender</c>: <c>Name@World</c>.</summary>
    public static string GetSender(IPlayerCharacter player)
    {
        ArgumentNullException.ThrowIfNull(player);

        var worldName = player.HomeWorld.ValueNullable?.Name.ToString()
            ?? player.HomeWorld.RowId.ToString(CultureInfo.InvariantCulture);
        return $"{player.Name}@{worldName}";
    }

    private ExcelSheet<Item> GetItemSheet()
        => _context.DataManager.GetExcelSheet<Item>()
            ?? throw new InvalidOperationException("The Item Excel sheet is unavailable.");

    private HashSet<uint> BuildTradeableItems()
    {
        var tradeable = new HashSet<uint>();
        foreach (var item in GetItemSheet())
        {
            if (!item.IsUntradable)
                tradeable.Add(item.RowId);
        }

        return tradeable;
    }
}

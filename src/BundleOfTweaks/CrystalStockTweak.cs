using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// Vault addition (not upstream): remembers how many crystals every character carries and
/// lists only characters above 8,000, broken down by each shard, crystal and cluster. The game
/// only loads the inventory of the logged-in character, so a character is recorded whenever it
/// logs in while this option is enabled.
/// </summary>
internal sealed unsafe class CrystalStockTweak : BundleTweak
{
    public const string FeatureId = "CrystalStockOverview";

    // Shards are items 2-7, crystals 8-13 and clusters 14-19 (six elements each).
    private const uint FirstCrystalItemId = 2;
    private const uint LastCrystalItemId = 19;

    // Crystals normally live in the crystal bag; the normal bags are counted as well in
    // case a stack was moved there.
    private static readonly InventoryType[] CountedContainers =
    [
        InventoryType.Inventory1,
        InventoryType.Inventory2,
        InventoryType.Inventory3,
        InventoryType.Inventory4,
        InventoryType.Crystals,
    ];

    private CrystalStockBook? _book;

    public CrystalStockTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Crystal Stock Overview";

    public override string Description =>
        "Tracks the crystals of every character you log in with and lists only characters with more than 9,000 of a single crystal type.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _book = new CrystalStockBook(Config);
        Track(Context.SubscribeLogin(Scan));
        Scan();
    }

    protected override void OnDisable() => _book = null;

    public override void DrawSettings()
    {
        if (_book is null)
            return;

        var characters = _book.AboveThreshold();
        if (characters.Count == 0)
        {
            ImGui.TextDisabled(
                $"No tracked character has more than {CrystalStockBook.DisplayThreshold:N0} of a single crystal type yet.");
        }
        else
        {
            var itemSheet = Context.DataManager.GetExcelSheet<Item>();
            foreach (var character in characters)
            {
                ImGui.BulletText($"{character.Name} @ {character.World}");
                ImGui.Indent();
                foreach (var (itemId, count) in character.EntriesAboveThreshold())
                {
                    var itemName = itemSheet.TryGetRow(itemId, out var row)
                        ? row.Name.ToString()
                        : $"Item {itemId}";
                    ImGui.Text($"{itemName}: {count:N0}");
                }

                ImGui.Unindent();
            }
        }

        ImGui.TextDisabled(
            "A character is recorded once whenever it logs in while this option is enabled.");
        if (ImGui.SmallButton("Clear tracked characters"))
        {
            _book.Clear();
            SaveConfig();
        }
    }

    private void Scan()
    {
        if (_book is null || !Context.IsLoggedIn)
            return;

        var player = Context.ObjectTable.LocalPlayer;
        var manager = InventoryManager.Instance();
        if (player is null || manager is null)
            return;

        var contentId = PlayerState.Instance()->ContentId;
        if (contentId == 0)
            return;

        var counts = new Dictionary<uint, long>();
        foreach (var containerType in CountedContainers)
        {
            var container = manager->GetInventoryContainer(containerType);
            if (container is null || !container->IsLoaded)
                continue;

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = container->GetInventorySlot(slot);
                if (item is null || item->ItemId < FirstCrystalItemId || item->ItemId > LastCrystalItemId)
                    continue;

                counts[item->ItemId] = counts.GetValueOrDefault(item->ItemId) + item->Quantity;
            }
        }

        var world = player.HomeWorld.ValueNullable?.Name.ToString()
            ?? player.HomeWorld.RowId.ToString(CultureInfo.InvariantCulture);
        if (_book.Record(contentId, player.Name.TextValue, world, counts, DateTimeOffset.Now))
            SaveConfig();
    }
}

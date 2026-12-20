using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.Viwi;

/// <summary>
/// Shows a small helper next to the FC workshop shops for buying Ceruleum Tanks with company
/// credits and Grade 6 Dark Matter with gil. Port of VIWI's Workshoppa shop calculators,
/// without the Grindstone shop. The workshop crafting queue is a separate option.
/// </summary>
internal sealed unsafe class ViwiWorkshoppaShopTweak : ViwiTweak
{
    public const string FeatureId = "Workshoppa";

    private const uint CeruleumTankItemId = 10155;
    private const uint DarkMatterClusterItemId = 10335;
    private const uint Grade6DarkMatterItemId = 10386;
    private const int MaxStack = 999;

    private enum ShopKind
    {
        None,
        CeruleumTank,
        RepairKit,
    }

    private readonly List<IDisposable> _subscriptions = [];
    private ShopKind _kind;
    private AtkUnitBase* _shopAddon;
    private uint _currency;
    private uint _price;
    private uint _owned;
    private uint _itemId;
    private int _stacksToBuy = 1;
    private bool _fillPartialStacks = true;

    public ViwiWorkshoppaShopTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Workshoppa Shop Helpers";

    public override string Description =>
        "Calculates and buys Ceruleum Tanks and Grade 6 Dark Matter for the FC workshop shops.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        Track(Context.SubscribeUiDraw(Draw));
        _subscriptions.Add(Context.SubscribeAddonEvent(AddonEvent.PostSetup, "FreeCompanyCreditShop", OnShopAddon));
        _subscriptions.Add(Context.SubscribeAddonEvent(AddonEvent.PostRefresh, "FreeCompanyCreditShop", OnShopAddon));
        _subscriptions.Add(Context.SubscribeAddonEvent(AddonEvent.PreFinalize, "FreeCompanyCreditShop", OnShopFinalize));
        _subscriptions.Add(Context.SubscribeAddonEvent(AddonEvent.PostSetup, "Shop", OnShopAddon));
        _subscriptions.Add(Context.SubscribeAddonEvent(AddonEvent.PostRefresh, "Shop", OnShopAddon));
        _subscriptions.Add(Context.SubscribeAddonEvent(AddonEvent.PreFinalize, "Shop", OnShopFinalize));
    }

    protected override void OnDisable()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
        _subscriptions.Clear();
        _kind = ShopKind.None;
        _shopAddon = null;
    }

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 260f))
        {
            var ceruleum = GetBool("CeruleumTankCalculator", true);
            if (Widgets.ToggleRow("Ceruleum tank calculator", "Shows the helper in the FC credit shop.", ref ceruleum))
            {
                SetValue("CeruleumTankCalculator", ceruleum);
                SaveConfig();
            }

            var repair = GetBool("RepairKitCalculator", true);
            if (Widgets.ToggleRow("Repair kit calculator", "Shows the helper in the shop when you carry Dark Matter Clusters.", ref repair))
            {
                SetValue("RepairKitCalculator", repair);
                SaveConfig();
            }
        }
    }

    private void OnShopAddon(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon is null || !addon->IsVisible)
            return;

        _shopAddon = addon;
        if (string.Equals(args.AddonName, "FreeCompanyCreditShop", StringComparison.Ordinal))
        {
            if (!GetBool("CeruleumTankCalculator", true))
                return;
            ReadFreeCompanyShop(addon);
            return;
        }

        if (!GetBool("RepairKitCalculator", true))
            return;
        ReadRegularShop(addon);
    }

    private void OnShopFinalize(AddonEvent type, AddonArgs args)
    {
        if (_shopAddon is not null && args.Addon.Address == (nint)_shopAddon)
        {
            _kind = ShopKind.None;
            _shopAddon = null;
        }
    }

    private void ReadFreeCompanyShop(AtkUnitBase* addon)
    {
        _kind = ShopKind.None;
        if (addon->AtkValuesCount != 170)
            return;

        var values = addon->AtkValues;
        _currency = values[3].UInt;
        var itemCount = values[9].UInt;
        if (itemCount == 0)
            return;

        for (var i = 0; i < itemCount; i++)
        {
            if (values[30 + i].UInt != CeruleumTankItemId)
                continue;

            _kind = ShopKind.CeruleumTank;
            _itemId = CeruleumTankItemId;
            _price = values[130 + i].UInt;
            _owned = values[90 + i].UInt;
            return;
        }
    }

    private void ReadRegularShop(AtkUnitBase* addon)
    {
        _kind = ShopKind.None;
        if (GetItemCount(DarkMatterClusterItemId) == 0 || addon->AtkValuesCount != 625)
            return;

        var values = addon->AtkValues;
        if (values[0].UInt != 0) // not on the "Current Stock" tab
            return;

        var itemCount = values[2].UInt;
        if (itemCount == 0)
            return;

        _currency = (uint)Math.Max(0, GetItemCount(1)); // gil
        for (var i = 0; i < itemCount; i++)
        {
            if (values[441 + i].UInt != Grade6DarkMatterItemId)
                continue;

            _kind = ShopKind.RepairKit;
            _itemId = Grade6DarkMatterItemId;
            _price = values[75 + i].UInt;
            _owned = values[136 + i].UInt;
            return;
        }
    }

    private void Draw()
    {
        if (_kind == ShopKind.None || _shopAddon is null || !_shopAddon->IsVisible)
            return;

        var missing = GetMissingItems();
        var maxAffordable = _price == 0 ? 0 : (int)(_currency / _price);
        var toBuy = Math.Min(maxAffordable, missing);

        ImGui.SetNextWindowSize(new Vector2(300, 0), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin($"Workshoppa helper##viwiWorkshoppa_{_kind}", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse))
        {
            ImGui.End();
            return;
        }

        try
        {
            ImGui.TextUnformatted(_kind == ShopKind.CeruleumTank ? "Ceruleum Tanks" : "Repair Kits");
            ImGui.Separator();

            if (_kind == ShopKind.CeruleumTank)
            {
                ImGui.Text($"Ceruleum Tanks: {GetItemCount(CeruleumTankItemId):N0}");
                ImGui.SetNextItemWidth(100f);
                ImGui.InputInt("Stacks to buy", ref _stacksToBuy);
                _stacksToBuy = Math.Max(0, _stacksToBuy);
                ImGui.Checkbox("Fill partial stacks", ref _fillPartialStacks);
            }
            else
            {
                ImGui.Text($"Dark Matter Clusters: {GetItemCount(DarkMatterClusterItemId):N0}");
                ImGui.Text($"Grade 6 Dark Matter: {_owned:N0}");
            }

            ImGui.Text($"Credits: {_currency:N0}");
            ImGui.Text($"Owned: {_owned:N0}");
            ImGui.Text($"Missing: {missing:N0}");
            ImGui.Text($"Price each: {_price:N0}");
            ImGui.Text($"Max affordable: {maxAffordable:N0}");

            if (toBuy <= 0)
                return;

            if (ImGui.Button($"Auto-Buy {toBuy:N0} for {(long)toBuy * _price:N0}"))
                TriggerPurchase(toBuy);
        }
        finally
        {
            ImGui.End();
        }
    }

    private int GetMissingItems()
    {
        if (_kind == ShopKind.CeruleumTank)
        {
            var owned = GetItemCount(CeruleumTankItemId);
            var missing = _stacksToBuy * MaxStack;
            if (_fillPartialStacks && owned % MaxStack > 0)
                missing += MaxStack - (owned % MaxStack);
            return Math.Max(0, missing);
        }

        var clusters = GetItemCount(DarkMatterClusterItemId);
        return Math.Max(0, clusters * 5 - (int)_owned);
    }

    private void TriggerPurchase(int quantity)
    {
        if (_shopAddon is null)
            return;

        if (_kind == ShopKind.RepairKit)
        {
            // The regular Shop add-on expects four Int values: type, position, buy now, unused.
            var shopValues = stackalloc AtkValue[4];
            shopValues[0].Type = AtkValueType.Int;
            shopValues[0].Int = 0;
            shopValues[1].Type = AtkValueType.Int;
            shopValues[1].Int = (int)GetShopPosition();
            shopValues[2].Type = AtkValueType.Int;
            shopValues[2].Int = quantity;
            shopValues[3].Type = 0;
            shopValues[3].Int = 0;
            _shopAddon->FireCallback(4, shopValues);
            return;
        }

        var values = stackalloc AtkValue[3];
        values[0].Type = AtkValueType.Int;
        values[0].Int = 0;
        values[1].Type = AtkValueType.UInt;
        values[1].UInt = GetShopPosition();
        values[2].Type = AtkValueType.UInt;
        values[2].UInt = (uint)quantity;
        _shopAddon->FireCallback(3, values);
    }

    private uint GetShopPosition()
    {
        if (_shopAddon is null)
            return 0;

        var values = _shopAddon->AtkValues;
        if (_kind == ShopKind.CeruleumTank)
        {
            var count = values[9].UInt;
            for (var i = 0; i < count; i++)
                if (values[30 + i].UInt == _itemId)
                    return (uint)i;
        }
        else
        {
            var count = values[2].UInt;
            for (var i = 0; i < count; i++)
                if (values[441 + i].UInt == _itemId)
                    return (uint)i;
        }

        return 0;
    }

    private static int GetItemCount(uint itemId)
    {
        var manager = InventoryManager.Instance();
        return manager is null ? 0 : manager->GetInventoryItemCount(itemId, checkEquipped: false, checkArmory: false);
    }
}

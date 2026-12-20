using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>
/// Adds deposit and withdraw entries to the FC chest context menus, optionally as a
/// Ctrl + right click shortcut.
/// </summary>
internal sealed unsafe class FcChestQuickDepositTweak : TweakDefinition
{
    public const string FeatureId = "FCChestQuickDeposit";

    private static readonly SeString DepositString = new SeString(new TextPayload("Deposit into FC Chest"));
    private static readonly SeString WithdrawString = new SeString(new TextPayload("Withdraw from FC Chest"));

    // Moving crystals in or out of the FC chest opens an InputNumeric prompt; this is the amount to auto-fill.
    private int? _pendingCrystalAmount;
    private DateTime _pendingCrystalTime;
    private bool _closeContextMenu;
    private long _autoConfirmUntil;
    private long _exchangeableValue;
    private bool _chestVisible;

    public FcChestQuickDepositTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "FC Chest Quick Deposit & Withdraw";

    public override string Description =>
        "Adds a context menu to items whilst the FC chest is open to quickly deposit them, or withdraw them from the chest.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        Context.ContextMenu.OnMenuOpened += OnMenuOpened;
        OnCleanup(() => Context.ContextMenu.OnMenuOpened -= OnMenuOpened);
        Track(Context.SubscribeAddonEvent(AddonEvent.PostSetup, "InputNumeric", OnInputNumeric));
        Track(Context.SubscribeAddonEvent(AddonEvent.PostSetup, "FreeCompanyChest", OnChestSetup));
        Track(Context.SubscribeAddonEvent(AddonEvent.PostDraw, "FreeCompanyChest", OnChestPostDraw));
        Track(Context.SubscribeAddonEvent(AddonEvent.PreFinalize, "FreeCompanyChest", OnChestFinalize));
        Track(Context.SubscribeUiDraw(DrawValueOverlay));
        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
    }

    protected override void OnDisable()
    {
        _pendingCrystalAmount = null;
        _closeContextMenu = false;
        _autoConfirmUntil = 0;
        _exchangeableValue = 0;
        _chestVisible = false;
    }

    private void OnFrameworkUpdate()
    {
        if (!_closeContextMenu)
            return;

        _closeContextMenu = false;
        var menu = PandoraNative.GetAddon(Context, "ContextMenu");
        if (menu != null && menu->IsVisible)
            menu->Close(true);
    }

    private void SetPendingCrystalAmount(int amount)
    {
        _pendingCrystalAmount = amount;
        _pendingCrystalTime = DateTime.Now;
    }

    private void ArmNumericConfirm()
    {
        if (PandoraJson.Bool(Config, "AutoConfirmNumeric", true))
            _autoConfirmUntil = Environment.TickCount64 + 2000;
    }

    private void OnInputNumeric(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null || !addon->IsVisible)
            return;

        if (_pendingCrystalAmount is { } amount)
        {
            _pendingCrystalAmount = null;
            if ((DateTime.Now - _pendingCrystalTime).TotalSeconds > 3)
                return;

            // Clamp to the prompt's maximum if it exposes one.
            if (addon->AtkValuesCount > 3)
            {
                var maxValue = addon->AtkValues[3];
                var max = maxValue.Type switch
                {
                    AtkValueType.Int => maxValue.Int,
                    AtkValueType.UInt => (int)maxValue.UInt,
                    _ => 0,
                };
                if (max > 0)
                    amount = Math.Min(amount, max);
            }

            Context.PluginLog.Debug($"FC Chest: auto-filling crystal amount {amount}.");
            PandoraNative.FireCallback(addon, true, new AtkValue { Type = AtkValueType.Int, Int = amount });
            return;
        }

        if (!PandoraJson.Bool(Config, "AutoConfirmNumeric", true) || Environment.TickCount64 > _autoConfirmUntil)
            return;

        _autoConfirmUntil = 0;
        if (addon->AtkValuesCount <= 3)
            return;

        var value = addon->AtkValues[3];
        var callback = value.Type switch
        {
            AtkValueType.Int => value.Int,
            AtkValueType.UInt => (int)value.UInt,
            _ => 0,
        };
        if (callback <= 0)
            return;

        Context.PluginLog.Debug($"FC Chest: auto-confirming the numeric prompt with {callback}.");
        PandoraNative.FireCallback(addon, true, new AtkValue { Type = AtkValueType.Int, Int = callback });
    }

    private void OnChestSetup(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null)
            return;

        _chestVisible = true;
        var page = PandoraJson.Int(Config, "DefaultPage", 0);
        var nodeId = page switch
        {
            >= 1 and <= 5 => (uint)(9 + page),
            6 => 15u,
            _ => 0u,
        };
        if (nodeId == 0)
            return;

        var component = addon->GetComponentByNodeId(nodeId);
        if (component != null)
            ClickNode(addon, (AtkResNode*)component->OwnerNode);
    }

    private void OnChestPostDraw(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null || !addon->IsVisible)
        {
            _chestVisible = false;
            return;
        }

        _chestVisible = true;
        if (!PandoraJson.Bool(Config, "ShowExchangeableValue", true))
        {
            _exchangeableValue = 0;
            return;
        }

        if (Environment.TickCount64 < _nextValueRefresh)
            return;

        _nextValueRefresh = Environment.TickCount64 + 1000;
        _exchangeableValue = TryGetExchangeableValue(addon, out var value) ? value : 0;
    }

    private void OnChestFinalize(AddonEvent type, AddonArgs args)
    {
        _chestVisible = false;
        _exchangeableValue = 0;
        _autoConfirmUntil = 0;
    }

    private long _nextValueRefresh;
    private uint[]? _exchangeableItemIds;

    private uint[] ExchangeableItemIds
        => _exchangeableItemIds ??= [.. Context.DataManager.GetExcelSheet<Item>()
            .Where(item => item.RowId > 0 && item.ItemSortCategory.Value.Param == 150)
            .Select(item => item.RowId)];

    private bool TryGetExchangeableValue(AtkUnitBase* addon, out long totalPrice)
    {
        totalPrice = 0;
        var page = GetCurrentFCPage(addon);
        if (page == InventoryType.Invalid || page == InventoryType.FreeCompanyCrystals)
            return false;

        var manager = InventoryManager.Instance();
        if (manager == null)
            return false;

        var itemSheet = Context.DataManager.GetExcelSheet<Item>();
        foreach (var itemId in ExchangeableItemIds)
        {
            if (!itemSheet.TryGetRow(itemId, out var itemData))
                continue;

            var count = manager->GetItemCountInContainer(itemId, page);
            if (count <= 0)
                continue;

            totalPrice += (long)count * itemData.PriceLow;
        }

        return totalPrice > 0;
    }

    private void DrawValueOverlay()
    {
        if (!_chestVisible || _exchangeableValue <= 0 || !PandoraJson.Bool(Config, "ShowExchangeableValue", true))
            return;

        if (!PandoraNative.TryGetVisibleAddon(Context, "FreeCompanyChest", out var addon) || addon->RootNode == null)
            return;

        var root = addon->RootNode;
        var scale = root->ScaleX > 0f ? root->ScaleX : 1f;
        var width = Math.Max(180f, 190f * scale);
        var height = Math.Max(38f, 42f * scale);
        var position = new Vector2(
            root->ScreenX + ((Math.Max(1f, root->Width * scale) - width) * 0.5f),
            Math.Max(0f, root->ScreenY - height - (6f * scale)));

        const ImGuiWindowFlags flags =
            ImGuiWindowFlags.NoDecoration
            | ImGuiWindowFlags.NoBackground
            | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoDocking
            | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoNav
            | ImGuiWindowFlags.NoInputs;

        ImGui.SetNextWindowPos(position, ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(width, height), ImGuiCond.Always);
        if (!ImGui.Begin("##fcChestExchangeableValue", flags))
        {
            ImGui.End();
            return;
        }

        var min = ImGui.GetWindowPos();
        var max = min + new Vector2(width, height);
        var drawList = ImGui.GetWindowDrawList();
        var rounding = 5f * scale;
        drawList.AddRectFilled(min, max, ImGui.ColorConvertFloat4ToU32(new Vector4(0.05f, 0.05f, 0.04f, 0.82f)), rounding);
        drawList.AddRect(min, max, ImGui.ColorConvertFloat4ToU32(new Vector4(0.92f, 0.76f, 0.34f, 0.82f)), rounding, ImDrawFlags.None, Math.Max(1f, scale));
        drawList.AddText(min + new Vector2(9f * scale, 6f * scale), ImGui.ColorConvertFloat4ToU32(new Vector4(0.82f, 0.82f, 0.76f, 1f)), "Exchangeable value");
        drawList.AddText(min + new Vector2(9f * scale, 21f * scale), ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.86f, 0.38f, 1f)), $"{_exchangeableValue:N0} gil");

        ImGui.End();
    }

    private static void ClickNode(AtkUnitBase* addon, AtkResNode* node)
    {
        if (addon == null || node == null)
            return;

        var evt = node->AtkEventManager.Event;
        if (evt == null)
            return;

        addon->ReceiveEvent((AtkEventType)25, (int)evt->Param, evt);
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (args.AddonName == "ArmouryBoard")
            return;

        // Right-clicking an item inside the FC chest opens a Default menu with no slot info,
        // so the item is worked out from the hovered item and the visible chest container.
        if (args.AddonName == "FreeCompanyChest" && args.MenuType == ContextMenuType.Default)
        {
            AddWithdrawItem(args);
            return;
        }

        if (args.MenuType != ContextMenuType.Inventory)
            return;

        var target = (args.Target as MenuTargetInventory)?.TargetItem;
        if (target is null)
            return;

        var inventoryItem = target.Value;
        var menuItem = CheckInventoryItem(inventoryItem.ItemId, inventoryItem.IsHq, inventoryItem.Quantity);
        if (menuItem is null)
            return;

        if (ShortcutPressed && PandoraNative.TryGetVisibleAddon(Context, "FreeCompanyChest", out var chest))
        {
            DepositItem(inventoryItem.ItemId, chest, inventoryItem.IsHq, inventoryItem.Quantity);
            _closeContextMenu = true;
            return;
        }

        args.AddMenuItem(menuItem);
    }

    private MenuItem? CheckInventoryItem(uint itemId, bool itemHq, int itemAmount)
    {
        if (!PandoraNative.TryGetVisibleAddon(Context, "FreeCompanyChest", out var addon))
            return null;

        if (itemId >= 1_000_000)
            itemId -= 1_000_000;

        if (!IsCrystal(itemId))
        {
            if (addon->UldManager.NodeListCount > 7)
            {
                if (addon->UldManager.NodeList[4]->IsVisible())
                    return null;
                if (addon->UldManager.NodeList[7]->IsVisible())
                    return null;
            }
        }

        if (!Context.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var sheetItem))
            return null;

        if (sheetItem.IsUntradable)
            return null;

        var menu = new MenuItem
        {
            Prefix = Dalamud.Game.Text.SeIconChar.BoxedLetterP,
            Name = DepositString,
        };
        menu.OnClicked += _ => DepositItem(itemId, addon, itemHq, itemAmount);
        return menu;
    }

    // Shards (2-7), crystals (8-13) and clusters (14-19).
    private static bool IsCrystal(uint itemId) => itemId is >= 2 and <= 19;

    private bool ShortcutPressed => PandoraJson.Bool(Config, "UseShortcut", false) && ImGui.GetIO().KeyCtrl;

    private void DepositCrystal(uint itemId)
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return;

        var source = manager->GetInventoryContainer(InventoryType.Crystals);
        var destination = manager->GetInventoryContainer(InventoryType.FreeCompanyCrystals);
        if (source == null || destination == null || !source->IsLoaded || !destination->IsLoaded)
            return;

        short sourceSlot = -1;
        var amount = 0;
        for (var i = 0; i < source->Size; i++)
        {
            var item = source->GetInventorySlot(i);
            if (item->ItemId != itemId || item->Quantity <= 0)
                continue;

            sourceSlot = item->Slot;
            amount = item->Quantity;
            break;
        }

        if (sourceSlot == -1)
            return;

        var destinationSlot = FindCrystalSlot(InventoryType.FreeCompanyCrystals, itemId);
        if (destinationSlot == -1)
            return;

        try
        {
            var agent = AgentFreeCompanyChest.Instance();
            if (agent == null)
                return;

            SetPendingCrystalAmount(amount);
            agent->MoveItemInChest(
                InventoryType.Crystals,
                (uint)sourceSlot,
                InventoryType.FreeCompanyCrystals,
                (uint)destinationSlot);
        }
#pragma warning disable CA1031 // A failed chest move must not break the context menu.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "FC Chest: could not deposit a crystal.");
        }
#pragma warning restore CA1031
    }

    private void AddWithdrawItem(IMenuOpenedArgs args)
    {
        if (!PandoraNative.TryGetVisibleAddon(Context, "FreeCompanyChest", out var chest))
            return;

        var hovered = Context.GameGui.HoveredItem;
        if (hovered == 0 || hovered >= 2_000_000)
            return;

        var hq = hovered >= 1_000_000;
        var itemId = (uint)(hovered % 500_000);

        // Crystals only live in the crystal container; everything else can be on any of the
        // five chest pages, so the item is searched for instead of trusting the page tabs.
        InventoryType container;
        short slot;
        int quantity;
        if (IsCrystal(itemId))
        {
            container = InventoryType.FreeCompanyCrystals;
            slot = FindChestSlot(container, itemId, hq, out quantity);
        }
        else
        {
            slot = FindChestSlotInAnyPage(chest, itemId, hq, out quantity, out container);
        }

        if (slot == -1)
        {
            Context.PluginLog.Debug($"FC Chest: could not find hovered item {hovered} in any chest page.");
            LogChestSearch(itemId, hq);
            return;
        }

        if (ShortcutPressed)
        {
            WithdrawItem(container, slot, itemId, hq, quantity);
            _closeContextMenu = true;
            return;
        }

        var withdraw = new MenuItem
        {
            Prefix = Dalamud.Game.Text.SeIconChar.BoxedLetterP,
            Name = WithdrawString,
        };
        withdraw.OnClicked += _ => WithdrawItem(container, slot, itemId, hq, quantity);
        args.AddMenuItem(withdraw);
    }

    private static InventoryType GetCurrentFCPage(AtkUnitBase* addon)
    {
        var page = InventoryType.FreeCompanyPage1;
        for (var i = 101; i >= 97; i--)
        {
            if (i >= addon->UldManager.NodeListCount)
                continue;

            var radioButton = addon->UldManager.NodeList[i];
            if (radioButton == null || !radioButton->IsVisible())
                continue;

            var componentNode = radioButton->GetAsAtkComponentNode();
            if (componentNode == null || componentNode->Component == null)
                continue;

            if (componentNode->Component->UldManager.NodeListCount <= 2
                || componentNode->Component->UldManager.NodeList[2] == null
                || !componentNode->Component->UldManager.NodeList[2]->IsVisible())
            {
                continue;
            }

            page = i switch
            {
                101 => InventoryType.FreeCompanyPage1,
                100 => InventoryType.FreeCompanyPage2,
                99 => InventoryType.FreeCompanyPage3,
                98 => InventoryType.FreeCompanyPage4,
                97 => InventoryType.FreeCompanyPage5,
                _ => page,
            };
        }

        return page;
    }

    private static readonly InventoryType[] FcPages =
    [
        InventoryType.FreeCompanyPage1,
        InventoryType.FreeCompanyPage2,
        InventoryType.FreeCompanyPage3,
        InventoryType.FreeCompanyPage4,
        InventoryType.FreeCompanyPage5,
    ];

    /// <summary>
    /// Finds an item in the chest, checking the visible page first and then every other page.
    /// The page tab detection is only a preference, never a requirement.
    /// </summary>
    private static short FindChestSlotInAnyPage(
        AtkUnitBase* chest,
        uint itemId,
        bool hq,
        out int quantity,
        out InventoryType container)
    {
        var current = GetCurrentFCPage(chest);
        container = current;
        var slot = FindChestSlot(current, itemId, hq, out quantity);
        if (slot != -1)
            return slot;

        foreach (var page in FcPages)
        {
            if (page == current)
                continue;

            slot = FindChestSlot(page, itemId, hq, out quantity);
            if (slot == -1)
                continue;

            container = page;
            return slot;
        }

        quantity = 0;
        return -1;
    }

    /// <summary>Logs why a hovered chest item could not be resolved; only runs on a failed lookup.</summary>
    private void LogChestSearch(uint itemId, bool hq)
    {
        var manager = InventoryManager.Instance();
        foreach (var page in FcPages)
        {
            var container = manager == null ? null : manager->GetInventoryContainer(page);
            if (container == null)
            {
                Context.PluginLog.Debug($"FC Chest: {page} container unavailable.");
                continue;
            }

            var idMatches = 0;
            var qualityMatches = 0;
            for (var i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (item->ItemId != itemId)
                    continue;
                idMatches++;
                if (item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) == hq)
                    qualityMatches++;
            }

            Context.PluginLog.Debug(
                $"FC Chest: {page} loaded={container->IsLoaded} size={container->Size} "
                + $"idMatches={idMatches} qualityMatches={qualityMatches}.");
        }
    }

    private static short FindChestSlot(InventoryType containerType, uint itemId, bool hq, out int quantity)
    {
        quantity = 0;
        var manager = InventoryManager.Instance();
        if (manager == null)
            return -1;

        var container = manager->GetInventoryContainer(containerType);
        if (container == null || !container->IsLoaded)
            return -1;

        for (var i = 0; i < container->Size; i++)
        {
            var item = container->GetInventorySlot(i);
            if (item->ItemId != itemId)
                continue;
            if (item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) != hq)
                continue;

            quantity = item->Quantity;
            return item->Slot;
        }

        return -1;
    }

    private void WithdrawItem(InventoryType sourceContainer, short sourceSlot, uint itemId, bool itemHq, int quantity)
    {
        if (itemId >= 1_000_000)
            itemId -= 1_000_000;

        InventoryType destinationContainer;
        short destinationSlot;
        if (IsCrystal(itemId))
        {
            destinationContainer = InventoryType.Crystals;
            destinationSlot = FindCrystalSlot(InventoryType.Crystals, itemId);
            var bag = InventoryManager.Instance()->GetInventoryContainer(InventoryType.Crystals);
            if (destinationSlot == -1
                || bag == null
                || !Context.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var crystalRow))
            {
                return;
            }

            // Only withdraw what fits in the crystal bag.
            var held = bag->GetInventorySlot(destinationSlot)->Quantity;
            var amount = Math.Min(quantity, (int)crystalRow.StackSize - held);
            if (amount <= 0)
            {
                Context.PluginLog.Debug($"FC Chest: crystal bag full for item {itemId}.");
                return;
            }

            SetPendingCrystalAmount(amount);
        }
        else
        {
            destinationContainer = FindPlayerInventorySlot(itemId, itemHq, quantity, out destinationSlot);
        }

        if (destinationSlot == -1)
        {
            Context.PluginLog.Debug($"FC Chest: no free inventory slot to withdraw item {itemId}.");
            return;
        }

        try
        {
            var agent = AgentFreeCompanyChest.Instance();
            if (agent == null)
                return;

            agent->MoveItemInChest(
                sourceContainer,
                (uint)sourceSlot,
                destinationContainer,
                (uint)destinationSlot);
            if (!IsCrystal(itemId))
                ArmNumericConfirm();
        }
#pragma warning disable CA1031 // A failed chest move must not break the context menu.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "FC Chest: could not withdraw an item.");
        }
#pragma warning restore CA1031
    }

    private static short FindCrystalSlot(InventoryType containerType, uint itemId)
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return -1;

        var container = manager->GetInventoryContainer(containerType);
        if (container == null || !container->IsLoaded)
            return -1;

        for (var i = 0; i < container->Size; i++)
        {
            var item = container->GetInventorySlot(i);
            if (item->ItemId == itemId)
                return item->Slot;
        }

        // Crystal containers have a fixed slot per element/grade.
        return (short)(itemId - 2);
    }

    private InventoryType FindPlayerInventorySlot(uint itemId, bool itemHq, int quantity, out short slot)
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
        {
            slot = -1;
            return InventoryType.Inventory1;
        }

        var inventories = PandoraNative.PlayerInventoryTypes;

        if (Context.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var sheetItem)
            && sheetItem.StackSize > 1)
        {
            foreach (var inventory in inventories)
            {
                var container = manager->GetInventoryContainer(inventory);
                if (container == null)
                    continue;

                for (var i = 0; i < container->Size; i++)
                {
                    var item = container->GetInventorySlot(i);
                    if (item->ItemId != itemId)
                        continue;
                    if (item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) != itemHq)
                        continue;
                    if (item->Quantity + quantity > sheetItem.StackSize)
                        continue;

                    slot = item->Slot;
                    return inventory;
                }
            }
        }

        foreach (var inventory in inventories)
        {
            var container = manager->GetInventoryContainer(inventory);
            if (container == null)
                continue;

            for (var i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (item->ItemId != 0)
                    continue;

                slot = item->Slot;
                return inventory;
            }
        }

        slot = -1;
        return InventoryType.Inventory1;
    }

    private void DepositItem(uint itemId, AtkUnitBase* addon, bool itemHq, int itemAmount)
    {
        if (itemId >= 1_000_000)
            itemId -= 1_000_000;

        if (IsCrystal(itemId))
        {
            DepositCrystal(itemId);
            return;
        }

        var fcPage = (uint)GetCurrentFCPage(addon);
        var sourceInventory = GetInventoryItemPage(itemId, itemHq, itemAmount, out var sourceSlot);
        var destinationSlot = CheckFCChestSlots(fcPage, itemId, itemAmount, itemHq);
        if (sourceInventory is null || destinationSlot == -1)
            return;

        try
        {
            var agent = AgentFreeCompanyChest.Instance();
            if (agent == null)
                return;

            agent->MoveItemInChest(
                sourceInventory.Value,
                (uint)sourceSlot,
                (InventoryType)fcPage,
                (uint)destinationSlot);
            ArmNumericConfirm();
        }
#pragma warning disable CA1031 // A failed chest move must not break the context menu.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "FC Chest: could not deposit an item.");
        }
#pragma warning restore CA1031
    }

    private short CheckFCChestSlots(uint fcPage, uint itemId, int stack, bool itemHq)
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return -1;

        var container = manager->GetInventoryContainer((InventoryType)fcPage);
        if (container == null)
            return -1;

        if (!Context.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var sheetItem))
            return -1;

        for (var i = 0; i < container->Size; i++)
        {
            var item = container->GetInventorySlot(i);
            var isHq = item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality);
            if (isHq != itemHq)
                continue;
            if (item->ItemId == itemId && item->Quantity + stack <= sheetItem.StackSize)
                return item->Slot;
        }

        for (var i = 0; i < container->Size; i++)
        {
            var item = container->GetInventorySlot(i);
            if (item->ItemId == 0)
                return item->Slot;
        }

        return -1;
    }

    private InventoryType? GetInventoryItemPage(uint itemId, bool itemHq, int itemAmount, out short slot)
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
        {
            slot = -1;
            return null;
        }

        foreach (var inventory in PandoraNative.PlayerInventoryTypes)
        {
            var container = manager->GetInventoryContainer(inventory);
            if (container == null)
                continue;

            for (var i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (item->ItemId != itemId || item->Quantity != itemAmount)
                    continue;

                var isHq = item->Flags == InventoryItem.ItemFlags.HighQuality;
                if (isHq != itemHq)
                    continue;

                slot = item->Slot;
                return inventory;
            }
        }

        slot = -1;
        return null;
    }

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 220f))
        {
            var shortcut = PandoraJson.Bool(Config, "UseShortcut", false);
            if (Widgets.ToggleRow("Ctrl + right click shortcut", null, ref shortcut))
            {
                Config["UseShortcut"] = shortcut;
                SaveConfig();
            }

            var autoConfirm = PandoraJson.Bool(Config, "AutoConfirmNumeric", true);
            if (Widgets.ToggleRow("Auto-confirm numeric prompts", null, ref autoConfirm))
            {
                Config["AutoConfirmNumeric"] = autoConfirm;
                SaveConfig();
            }

            var showValue = PandoraJson.Bool(Config, "ShowExchangeableValue", true);
            if (Widgets.ToggleRow("Show exchangeable value", null, ref showValue))
            {
                Config["ShowExchangeableValue"] = showValue;
                SaveConfig();
            }
        }

        var page = PandoraJson.Int(Config, "DefaultPage", 0);
        string[] pages = ["Off", "Page 1", "Page 2", "Page 3", "Page 4", "Page 5", "Crystals"];
        ImGui.SetNextItemWidth(180f);
        if (ImGui.BeginCombo("Default chest page##fcDefaultPage", pages[Math.Clamp(page, 0, pages.Length - 1)]))
        {
            for (var i = 0; i < pages.Length; i++)
            {
                if (!ImGui.Selectable(pages[i], i == page))
                    continue;

                Config["DefaultPage"] = i;
                SaveConfig();
            }

            ImGui.EndCombo();
        }
    }
}

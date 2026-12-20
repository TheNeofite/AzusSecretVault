using AzusSecretVault.Core;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace AzusSecretVault.Dropbox;

/// <summary>An item slot and quantity that is moved into one trade window.</summary>
internal readonly record struct DropboxQueueEntry(InventoryType Type, int SlotId, int Quantity);

/// <summary>Stable identity of a tradeable item stack: item id plus high-quality flag.</summary>
internal readonly record struct DropboxItemDescriptor(uint Id, bool Hq);

/// <summary>One aggregated item entry of the item trade queue.</summary>
internal sealed class DropboxItemRecord
{
    public DropboxItemRecord(DropboxItemDescriptor descriptor, uint count)
    {
        Descriptor = descriptor;
        Count = count;
    }

    public DropboxItemDescriptor Descriptor { get; }
    public uint Count { get; set; }
}

/// <summary>
/// The original Dropbox trade automation and its two task queues, owned by one module instance.
/// </summary>
internal sealed unsafe class DropboxTradeController
{
    private const string TradeThrottleKey = "TradeArtificialThrottle";
    private const long FrameThrottleMilliseconds = 66;

    private readonly ModuleContext _context;
    private readonly DropboxSettings _settings;
    private readonly DropboxMemory _memory;
    private readonly DropboxItemCatalog _catalog;
    private readonly DropboxTaskQueue _tasks = new();
    private readonly DropboxThrottler _throttler = new();
    private readonly DropboxThrottler _frameThrottler = new();
    private string _tradePartnerName = string.Empty;
    private string? _tradeText;
    private int _offerBaseline = -1;

    public DropboxTradeController(
        ModuleContext context,
        DropboxSettings settings,
        DropboxMemory memory,
        DropboxItemCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(catalog);

        _context = context;
        _settings = settings;
        _memory = memory;
        _catalog = catalog;
    }

    public static IReadOnlyList<InventoryType> ValidInventories { get; } =
    [
        InventoryType.Inventory1,
        InventoryType.Inventory2,
        InventoryType.Inventory3,
        InventoryType.Inventory4,
        InventoryType.Crystals,
    ];

    public DropboxTaskQueue Tasks => _tasks;
    public bool ConfirmAllowed { get; set; }
    public int MaxGil { get; set; } = DropboxSettings.MaxGilPerTrade;
    public bool IsSuspended { get; set; }
    public bool IsOfferAvailable => _memory.IsAvailable;
    public string? OfferError => _memory.Error;
    public string TradePartnerName => _tradePartnerName;

    public void Update()
    {
        var error = _tasks.ConsumeError();
        if (error is not null)
        {
            _context.PluginLog.Error(error);
            _context.ChatGui.PrintError($"[{Plugin.DisplayName}] {error}");
        }

        if (!_context.IsLoggedIn || IsSuspended)
            return;

        _tasks.Update();

        if ((_settings.Active || _tasks.IsBusy) && _context.Condition[ConditionFlag.TradeOpen])
            UpdateTradeAccept();
    }

    public void OnChatMessage(IHandleableChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var logKind = (int)message.LogKind;
        if (logKind is 313 or 569)
        {
            var text = message.Message.TextValue;
            if (text.StartsWith("Trade request sent to", StringComparison.Ordinal)
                || text.EndsWith("wishes to trade with you.", StringComparison.Ordinal))
            {
                foreach (var payload in message.Message.Payloads)
                {
                    if (payload is not PlayerPayload player)
                        continue;

                    var worldName = player.World.ValueNullable?.Name.ToString()
                        ?? player.World.RowId.ToString(CultureInfo.InvariantCulture);
                    _tradePartnerName = $"{player.PlayerName}@{worldName}";
                    Notify($"You begin trade with {_tradePartnerName}.");
                    break;
                }
            }
        }
        else if (message.LogKind == XivChatType.SystemMessage)
        {
            var text = message.Message.TextValue;
            if (text == "Trade complete.")
            {
                Notify($"You finished trade with {_tradePartnerName}");
                _tradePartnerName = string.Empty;
            }
            else if (text == "Trade canceled.")
            {
                Notify("Trade canceled");
                _tradePartnerName = string.Empty;
            }
        }
    }

    public string GetItemName(uint itemId, bool hq) => _catalog.GetItemName(itemId, hq);

    public ushort GetItemIcon(uint itemId) => _catalog.GetItemIcon(itemId);

    public List<DropboxItemRecord> GetTradeableItems()
    {
        var records = new List<DropboxItemRecord>();
        var manager = InventoryManager.Instance();
        if (manager is null)
            return records;

        records.Add(new DropboxItemRecord(
            new DropboxItemDescriptor(1, false),
            (uint)manager->GetInventoryItemCount(1)));

        foreach (var inventory in ValidInventories)
        {
            var container = manager->GetInventoryContainer(inventory);
            if (container is null)
                continue;

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = container->GetInventorySlot(slot);
                if (item is null || item->ItemId == 0 || item->SpiritbondOrCollectability != 0
                    || item->GlamourId != 0)
                    continue;

                if (!_catalog.IsTradeable(item->ItemId))
                    continue;

                var descriptor = new DropboxItemDescriptor(
                    item->ItemId,
                    item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality));

                var existing = records.FindIndex(record => record.Descriptor == descriptor);
                if (existing >= 0)
                {
                    records[existing].Count += (uint)item->Quantity;
                }
                else
                {
                    records.Add(new DropboxItemRecord(descriptor, (uint)item->Quantity));
                }
            }
        }

        return records;
    }

    /// <summary>Queues the trades for the selected item quantities with the focus target.</summary>
    public bool BeginTradingWithFocusTarget(
        IReadOnlyDictionary<DropboxItemDescriptor, int> quantities,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(quantities);

        error = null;
        if (_context.TargetManager.FocusTarget is not IPlayerCharacter)
        {
            error = "Focus target your trade partner to begin trading.";
            return false;
        }

        var manager = InventoryManager.Instance();
        if (manager is null)
        {
            error = "The inventory is unavailable.";
            return false;
        }

        var entries = new List<DropboxQueueEntry>();
        var gil = 0;
        foreach (var (descriptor, selected) in quantities)
        {
            if (selected <= 0)
                continue;

            if (descriptor.Id == 1)
            {
                gil += selected;
                continue;
            }

            var remaining = selected;
            foreach (var inventory in ValidInventories)
            {
                var container = manager->GetInventoryContainer(inventory);
                if (container is null)
                    continue;

                for (var slot = 0; slot < container->Size && remaining > 0; slot++)
                {
                    var item = container->GetInventorySlot(slot);
                    if (item is null || item->ItemId != descriptor.Id)
                        continue;

                    if (item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) != descriptor.Hq)
                        continue;

                    var quantity = Math.Min(remaining, (int)item->Quantity);
                    if (quantity <= 0)
                        continue;

                    remaining -= quantity;
                    entries.Add(new DropboxQueueEntry(inventory, slot, quantity));
                }
            }
        }

        if (entries.Count == 0 && gil <= 0)
        {
            error = "Select at least one item to trade.";
            return false;
        }

        var index = 0;
        while (index < entries.Count || gil > 0)
        {
            var batch = new List<DropboxQueueEntry>(5);
            while (batch.Count < 5 && index < entries.Count)
                batch.Add(entries[index++]);

            var tradeGil = Math.Min(MaxGil, gil);
            gil -= tradeGil;
            EnqueueItemsToTrade(batch, tradeGil);
        }

        return true;
    }

    public void EnqueueItemsToTrade(IReadOnlyList<DropboxQueueEntry> entries, int gil)
    {
        ArgumentNullException.ThrowIfNull(entries);

        _tasks.Enqueue(() => { ConfirmAllowed = false; return true; }, "ConfirmAllowed = false");

        var focusTarget = _context.TargetManager.FocusTarget as IPlayerCharacter
            ?? throw new InvalidOperationException("Focus target a trade partner first.");
        var player = DropboxItemCatalog.GetSender(focusTarget);

        _tasks.Enqueue(() => UseTradeOn(player), $"UseTradeOn({player})");
        _tasks.Enqueue(WaitUntilTradeOpen, "Wait until the trade is open");

        if (gil > 0)
        {
            _tasks.Enqueue(OpenGilInput, "Open the gil input");
            _tasks.Enqueue(() => SetNumericInput(gil), $"Set the gil input to {gil}");
        }

        foreach (var entry in entries)
        {
            _tasks.Enqueue(() => TryOfferItem(entry), $"Offer {entry.Type} slot {entry.SlotId}");

            var slot = DropboxMemory.GetInventorySlot(entry.Type, entry.SlotId);
            var quantity = slot is null ? 0 : slot->Quantity;
            if (quantity > 1)
            {
                var amount = Math.Min(quantity, entry.Quantity);
                if (amount < 1)
                    throw new InvalidOperationException("The selected item quantity is invalid.");

                _tasks.Enqueue(() => SetNumericInput(amount), $"Set the quantity to {amount}");
            }
        }

        _tasks.Enqueue(() => { ConfirmAllowed = true; return true; }, "ConfirmAllowed = true");
        _tasks.Enqueue(WaitUntilTradeNotOpen, "Wait until the trade is closed");
        _tasks.DelayNext(15);
    }

    public void EnqueueTradeQueueEntry(DropboxTradeQueueEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var player = entry.Player;
        var gil = entry.Gil;

        _tasks.Enqueue(() => { ConfirmAllowed = false; return true; }, "ConfirmAllowed = false");
        _tasks.Enqueue(() => UseTradeOn(player), $"UseTradeOn({player})");
        _tasks.Enqueue(WaitUntilTradeOpen, "Wait until the trade is open");
        _tasks.Enqueue(OpenGilInput, "Open the gil input");
        _tasks.Enqueue(() => SetNumericInput(gil), $"Set the gil input to {gil}");
        _tasks.DelayNext(15);
        _tasks.Enqueue(() => { ConfirmAllowed = true; return true; }, "ConfirmAllowed = true");
        _tasks.Enqueue(WaitUntilTradeNotOpen, "Wait until the trade is closed");
        _tasks.Enqueue(() => RemoveTradeQueueEntry(entry), "Remove the finished trade from the queue");
        _tasks.DelayNext(15);
    }

    public void RunAllTradeQueue()
    {
        foreach (var entry in _settings.TradeQueue.ToList())
            EnqueueTradeQueueEntry(entry);
    }

    public void AddTradeQueueEntry(string player, int gil)
    {
        var name = player.Trim();
        if (name.Length == 0)
            return;

        var remaining = Math.Max(0, gil);
        while (remaining > DropboxSettings.MaxGilPerTrade)
        {
            _settings.TradeQueue.Add(new DropboxTradeQueueEntry
            {
                Player = name,
                Gil = DropboxSettings.MaxGilPerTrade,
            });
            remaining -= DropboxSettings.MaxGilPerTrade;
        }

        if (remaining > 0)
            _settings.TradeQueue.Add(new DropboxTradeQueueEntry { Player = name, Gil = remaining });
        SaveSettings();
    }

    public bool SaveSettings()
    {
        _settings.SaveTo(_context.Settings);
        if (_context.SaveSettings())
            return true;

        _context.PluginLog.Warning("The Dropbox module settings could not be saved.");
        return false;
    }

    public void StopTasks()
    {
        _offerBaseline = -1;
        _tasks.Abort();
    }

    public void OpenGilInputNow()
    {
        var addon = _context.GameGui.GetAddonByName<AtkUnitBase>("Trade", 1);
        if (DropboxMemory.IsAddonReady(addon))
            DropboxMemory.FireTradeGilCallback(addon);
    }

    public void SetNumericInputNow(int number)
    {
        var addon = _context.GameGui.GetAddonByName<AtkUnitBase>("InputNumeric", 1);
        if (DropboxMemory.IsAddonReady(addon))
            DropboxMemory.FireIntCallback(addon, number);
    }

    private bool RemoveTradeQueueEntry(DropboxTradeQueueEntry entry)
    {
        if (_settings.TradeQueue.Remove(entry))
            SaveSettings();

        return true;
    }

    private void UpdateTradeAccept()
    {
        var addon = _context.GameGui.GetAddonByName<AtkUnitBase>("Trade", 1);
        if (DropboxMemory.IsAddonReady(addon))
        {
            var ready = IsPartnerReady();
            if (_settings.AutoConfirmGil > 0
                && IsGilOfferHighEnough(addon, _settings.AutoConfirmGil))
            {
                ready = true;
            }

            if (_settings.AutoConfirm5
                && (GetMyTradeItemCount() == 5 || GetOtherTradeItemCount(addon) == 5))
            {
                ready = true;
            }

            var tradeButton = GetTradeButton(addon);

            if (_tasks.IsBusy)
                ready = ConfirmAllowed;

            if (ready)
            {
                if (tradeButton is not null
                    && tradeButton->IsEnabled
                    && _throttler.Check(TradeThrottleKey)
                    && _frameThrottler.Check(TradeThrottleKey)
                    && _throttler.Throttle("Delay", 200)
                    && _throttler.Throttle("ReadyTrade", 2000))
                {
                    _context.PluginLog.Information("Dropbox: locking the trade.");
                    if (!_settings.NoOp)
                        DropboxMemory.ClickButton(addon, tradeButton, 0);
                }
            }
            else
            {
                _throttler.Throttle(TradeThrottleKey, _settings.Delay, rethrottle: true);
                _frameThrottler.Throttle(TradeThrottleKey, FrameThrottleMilliseconds, rethrottle: true);
            }
        }
        else
        {
            _throttler.Throttle(TradeThrottleKey, _settings.Delay, rethrottle: true);
            _frameThrottler.Throttle(TradeThrottleKey, FrameThrottleMilliseconds, rethrottle: true);
        }

        var yesNo = GetSpecificYesno(GetTradeText());
        if (yesNo is not null
            && _throttler.Throttle("Delay", 200)
            && _throttler.Throttle("SelectYes", 2000))
        {
            _context.PluginLog.Information("Dropbox: confirming the trade.");
            if (!_settings.NoOp)
                DropboxMemory.ConfirmYes(yesNo);
        }
    }

    private static bool IsPartnerReady()
    {
        // Matches ECommons' TradeDetectionManager (PartnerReadyForTrade): the remote side has locked in.
        var manager = InventoryManager.Instance();
        return manager is not null && manager->TradeRemoteState == TradeState.LockedIn;
    }

    private static bool IsGilOfferHighEnough(AtkUnitBase* addon, int threshold)
    {
        var textNode = GetTextNode(addon, 6);
        if (textNode is null)
            return false;

        var text = textNode->NodeText.ExtractText();
        var digits = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (char.IsAsciiDigit(character))
                digits.Append(character);
        }

        return uint.TryParse(
                digits.ToString(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var gil)
            && gil >= (uint)threshold;
    }

    private int GetOtherTradeItemCount(AtkUnitBase* addon)
    {
        var count = 0;
        for (var i = 0; i < 5; i++)
        {
            var componentNode = GetComponentNode(addon, 15 + i);
            if (componentNode is null
                || componentNode->Component is null
                || componentNode->Component->UldManager.NodeList is null
                || componentNode->Component->UldManager.NodeListCount == 0)
            {
                continue;
            }

            var firstNode = componentNode->Component->UldManager.NodeList[0];
            if (firstNode != null && firstNode->IsVisible())
                count++;
        }

        return count;
    }

    private static AtkTextNode* GetTextNode(AtkUnitBase* addon, int index)
    {
        if (addon->UldManager.NodeList is null || addon->UldManager.NodeListCount <= index)
            return null;

        var node = addon->UldManager.NodeList[index];
        return node is null ? null : node->GetAsAtkTextNode();
    }

    private static AtkComponentNode* GetComponentNode(AtkUnitBase* addon, int index)
    {
        if (addon->UldManager.NodeList is null || addon->UldManager.NodeListCount <= index)
            return null;

        var node = addon->UldManager.NodeList[index];
        return node is null ? null : node->GetAsAtkComponentNode();
    }

    private static AtkComponentButton* GetTradeButton(AtkUnitBase* addon)
    {
        if (addon->UldManager.NodeList is null || addon->UldManager.NodeListCount <= 3)
            return null;

        var node = addon->UldManager.NodeList[3];
        return node is null ? null : node->GetAsAtkComponentButton();
    }

    private int GetMyTradeItemCount()
    {
        var count = 0;
        var manager = InventoryManager.Instance();
        var container = manager is null ? null : manager->GetInventoryContainer(InventoryType.HandIn);
        if (container is not null)
        {
            for (var i = 0; i < 5 && i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (item is not null && item->ItemId != 0)
                    count++;
            }
        }

        if (_context.GameGui.GetAddonByName<AtkUnitBase>("InputNumeric", 1) is not null)
            count--;

        return count;
    }

    private AtkUnitBase* GetSpecificYesno(string expectedText)
    {
        for (var i = 1; i < 100; i++)
        {
            var addon = _context.GameGui.GetAddonByName<AtkUnitBase>("SelectYesno", i);
            if (addon is null)
                return null;

            if (!DropboxMemory.IsAddonReady(addon))
                continue;

            try
            {
                var textNode = GetTextNode(addon, 15);
                if (textNode is null)
                    continue;

                var text = textNode->NodeText.ExtractText();
                if (string.Equals(text, expectedText, StringComparison.Ordinal))
                    return addon;
            }
#pragma warning disable CA1031 // A malformed add-on must not break the trade update.
            catch (Exception ex)
            {
                _context.PluginLog.Error(ex, "Dropbox could not read a SelectYesno add-on.");
                return null;
            }
#pragma warning restore CA1031
        }

        return null;
    }

    private string GetTradeText()
    {
        if (_tradeText is not null)
            return _tradeText;

        try
        {
            var sheet = _context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
            _tradeText = sheet is not null && sheet.TryGetRow(102223, out var row)
                ? row.Text.ToString()
                : string.Empty;
        }
#pragma warning disable CA1031 // A missing sheet row only disables the text check.
        catch (Exception)
        {
            _tradeText = string.Empty;
        }
#pragma warning restore CA1031

        return _tradeText;
    }

    private bool? UseTradeOn(string player)
    {
        IPlayerCharacter? targetPlayer = null;
        foreach (var gameObject in _context.ObjectTable)
        {
            if (gameObject is IPlayerCharacter playerCharacter
                && playerCharacter.IsTargetable
                && DropboxItemCatalog.GetSender(playerCharacter) == player)
            {
                targetPlayer = playerCharacter;
                break;
            }
        }

        if (targetPlayer is null)
            return false;

        if (_context.TargetManager.Target?.Address == targetPlayer.Address)
        {
            if (GenericThrottle() && _throttler.Throttle("TradeOpen", 3000))
            {
                var manager = InventoryManager.Instance();
                if (manager is null)
                    return false;

                manager->SendTradeRequest(targetPlayer.EntityId);
                return true;
            }
        }
        else if (GenericThrottle())
        {
            _context.TargetManager.Target = targetPlayer;
        }

        return false;
    }

    private bool? TryOfferItem(DropboxQueueEntry entry)
    {
        var addon = _context.GameGui.GetAddonByName<AtkUnitBase>("Trade", 1);
        if (!DropboxMemory.IsAddonReady(addon))
        {
            _offerBaseline = -1;
            return false;
        }

        // The original only treats the offer as done once the item shows up in the
        // hand-in slots; otherwise the following step would wait for an input that never opens.
        if (_offerBaseline < 0)
            _offerBaseline = GetMyTradeItemCount();

        if (GetMyTradeItemCount() > _offerBaseline)
        {
            _offerBaseline = -1;
            return true;
        }

        if (!GenericThrottle() || !_throttler.Throttle("OfferTrade", 250))
            return false;

        _memory.SafeOfferItemTrade(entry.Type, (ushort)entry.SlotId);
        return false;
    }

    private bool? OpenGilInput()
    {
        var addon = _context.GameGui.GetAddonByName<AtkUnitBase>("Trade", 1);
        if (!DropboxMemory.IsAddonReady(addon))
        {
            GenericThrottle(rethrottle: true);
            return false;
        }

        if (!GenericThrottle())
            return false;

        DropboxMemory.FireTradeGilCallback(addon);
        return true;
    }

    private bool? SetNumericInput(int number)
    {
        if (number < 0 || number > DropboxSettings.MaxGilPerTrade)
            throw new ArgumentOutOfRangeException(nameof(number));

        var addon = _context.GameGui.GetAddonByName<AtkUnitBase>("InputNumeric", 1);
        if (!DropboxMemory.IsAddonReady(addon))
        {
            GenericThrottle(rethrottle: true);
            return false;
        }

        if (!GenericThrottle())
            return false;

        DropboxMemory.FireIntCallback(addon, number);
        return true;
    }

    private bool? WaitUntilTradeOpen() => _context.Condition[ConditionFlag.TradeOpen];

    private bool? WaitUntilTradeNotOpen() => !_context.Condition[ConditionFlag.TradeOpen];

    private bool GenericThrottle(bool rethrottle = false)
        => _frameThrottler.Throttle("TaskThrottle", FrameThrottleMilliseconds, rethrottle);

    private void Notify(string text)
    {
        if (_settings.Silent)
            return;

        _context.ChatGui.Print($"[{Plugin.DisplayName}] {text}");
    }
}

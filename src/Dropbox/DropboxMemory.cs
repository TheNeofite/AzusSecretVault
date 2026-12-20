using AzusSecretVault.Core;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;

namespace AzusSecretVault.Dropbox;

/// <summary>Native inventory, add-on and item-offer access used by the Dropbox module.</summary>
internal sealed unsafe class DropboxMemory
{
// The item-offer signature is shared by Dropbox 1.0.0.6 and the installed 1.0.2.15 build; the
// module's reviewed source version is recorded in DropboxModule.cs.
    private const string OfferItemTradeSignature =
        "48 89 6C 24 ?? 48 89 74 24 ?? 57 48 83 EC 30 83 B9 ?? ?? ?? ?? ?? 41 8B F0";

    private delegate void OfferItemTradeDelegate(nint tradeAddress, ushort slot, InventoryType type);

    private readonly Hook<OfferItemTradeDelegate>? _offerItemTradeHook;

    public DropboxMemory(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.SigScanner.TryScanText(OfferItemTradeSignature, out var address) || address == nint.Zero)
        {
            Error = "The item-offer function was not found in this game version; item trading is unavailable.";
            return;
        }

        _offerItemTradeHook = context.GameInteropProvider.HookFromAddress<OfferItemTradeDelegate>(
            address,
            OfferItemTradeDetour);
        context.Track(_offerItemTradeHook);
    }

    public bool IsAvailable => _offerItemTradeHook is not null;
    public string? Error { get; }

    private void OfferItemTradeDetour(nint tradeAddress, ushort slot, InventoryType type)
    {
        if (_offerItemTradeHook is not null)
            _offerItemTradeHook.Original(tradeAddress, slot, type);
    }

    /// <summary>Moves one inventory slot into the open trade window through the game's own function.</summary>
    public void SafeOfferItemTrade(InventoryType type, ushort slot)
    {
        var hook = _offerItemTradeHook
            ?? throw new InvalidOperationException(Error ?? "Item trading is unavailable.");
        var uiModule = UIModule.Instance();
        if (uiModule is null)
            throw new InvalidOperationException("The UI module is unavailable.");

        var agent = uiModule->GetAgentModule()->GetAgentByInternalId(AgentId.Trade);
        if (agent is null)
            throw new InvalidOperationException("The trade agent is unavailable.");

        var item = GetInventorySlot(type, slot);
        if (item is null || item->ItemId == 0)
            throw new InvalidOperationException($"Attempted to trade an empty inventory slot {type}, {slot}.");

        // The trade agent's callback state begins 40 bytes into the agent, matching the
        // original plugin and its current API 15 build.
        hook.Original((nint)((byte*)agent + 40), slot, type);
    }

    public static InventoryItem* GetInventorySlot(InventoryType type, int slot)
    {
        var manager = InventoryManager.Instance();
        if (manager is null)
            return null;

        var container = manager->GetInventoryContainer(type);
        if (container is null || slot < 0 || slot >= container->Size)
            return null;

        return container->GetInventorySlot(slot);
    }

    public static bool IsAddonReady(AtkUnitBase* addon)
        => addon is not null && addon->IsReady && addon->IsVisible;

    /// <summary>Invokes an add-on button the same way the original plugin does.</summary>
    public static void ClickButton(AtkUnitBase* addon, AtkComponentButton* button, int which)
    {
        if (addon is null || button is null)
            return;

        // Replay the button's own registered event, like ECommons' ClickAddonButton. A freshly
        // built AtkEvent has EventType 0 and Param 0, which the add-on handlers may ignore.
        _ = which;
        var node = &button->AtkComponentBase.OwnerNode->AtkResNode;
        var atkEvent = (AtkEvent*)node->AtkEventManager.Event;
        if (atkEvent is null)
            return;

        addon->ReceiveEvent(atkEvent->State.EventType, (int)atkEvent->Param, atkEvent, null);
    }

    /// <summary>Confirms a SelectYesno dialog by clicking its yes button.</summary>
    public static void ConfirmYes(AtkUnitBase* selectYesno)
    {
        if (selectYesno is null)
            return;

        var button = ((AddonSelectYesno*)selectYesno)->YesButton;
        if (button is null)
            return;

        // The original force-enables a disabled yes button (NodeFlags bit 5) before clicking.
        if (!button->IsEnabled)
        {
            var flags = (ushort*)&button->AtkComponentBase.OwnerNode->AtkResNode.NodeFlags;
            *flags ^= 1 << 5;
        }

        ClickButton(selectYesno, button, 0);
    }

    /// <summary>Sends one integer callback value to an add-on.</summary>
    public static void FireIntCallback(AtkUnitBase* addon, int value)
    {
        if (addon is null)
            return;

        AtkValue* values = stackalloc AtkValue[1];
        values[0] = default;
        values[0].SetInt(value);
        addon->FireCallback(1, values, true);
    }

    /// <summary>Opens the gil input of the trade add-on (callback 2 plus a zero value).</summary>
    public static void FireTradeGilCallback(AtkUnitBase* addon)
    {
        if (addon is null)
            return;

        AtkValue* values = stackalloc AtkValue[2];
        values[0] = default;
        values[0].SetInt(2);
        values[1] = default;
        addon->FireCallback(2, values, true);
    }
}

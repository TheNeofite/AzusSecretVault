using AzusSecretVault.Core;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace AzusSecretVault.PandorasBox;

/// <summary>
/// Native add-on, callback, action and inventory access shared by the ported features.
/// </summary>
internal static unsafe class PandoraNative
{
    /// <summary>The game's default "no specific target" id for action checks.</summary>
    public const ulong NoTarget = 0xE000_0000;

    public static T* GetAddon<T>(ModuleContext context, string name, int index = 1)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return context.GameGui.GetAddonByName<T>(name, index);
    }

    public static AtkUnitBase* GetAddon(ModuleContext context, string name, int index = 1)
        => GetAddon<AtkUnitBase>(context, name, index);

    public static bool TryGetVisibleAddon(ModuleContext context, string name, out AtkUnitBase* addon, int index = 1)
    {
        addon = GetAddon(context, name, index);
        return addon != null && addon->IsVisible;
    }

    public static bool IsAddonReady(AtkUnitBase* addon)
        => addon != null && addon->IsVisible && addon->IsFullyLoaded();

    /// <summary>Fires an add-on callback with the given values, exactly like the game's own controls.</summary>
    public static void FireCallback(AtkUnitBase* addon, bool close, params AtkValue[] values)
    {
        if (addon == null)
            return;

        fixed (AtkValue* pointer = values)
            addon->FireCallback((uint)values.Length, pointer, close);
    }

    /// <summary>Clicks a native component button by invoking the event it is registered with.</summary>
    public static void ClickButton(AtkComponentButton* button, AtkUnitBase* addon)
    {
        if (button == null || addon == null)
            return;

        var node = &button->AtkComponentBase.OwnerNode->AtkResNode;
        var atkEvent = (AtkEvent*)node->AtkEventManager.Event;
        if (atkEvent == null)
            return;

        addon->ReceiveEvent(atkEvent->State.EventType, (int)atkEvent->Param, atkEvent, null);
    }

    /// <summary>Sends a chat or slash command through the game's own command shell.</summary>
    public static void SendCommand(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        var uiModule = UIModule.Instance();
        if (uiModule == null)
            return;

        using var text = new Utf8String(command);
        uiModule->ProcessChatBoxEntry(&text, IntPtr.Zero, false);
    }

    public static uint GetActionStatus(ActionType actionType, uint actionId, ulong targetId = NoTarget)
    {
        var actionManager = ActionManager.Instance();
        return actionManager == null
            ? uint.MaxValue
            : actionManager->GetActionStatus(actionType, actionId, targetId, true, true, null);
    }

    /// <summary>Uses an action when the game reports it as usable right now.</summary>
    public static bool TryUseAction(ActionType actionType, uint actionId, ulong targetId = NoTarget)
    {
        var actionManager = ActionManager.Instance();
        if (actionManager == null)
            return false;

        if (actionManager->GetActionStatus(actionType, actionId, targetId, true, true, null) != 0)
            return false;

        return actionManager->UseAction(
            actionType,
            actionId,
            targetId,
            0,
            ActionManager.UseActionMode.None,
            0,
            null);
    }

    /// <summary>Counts the empty slots in the four player inventory pages.</summary>
    public static int GetFreeInventorySlots()
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return 0;

        var slots = 0;
        foreach (var type in PlayerInventoryTypes)
        {
            var container = manager->GetInventoryContainer(type);
            if (container == null)
                continue;

            for (var i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (item != null && item->ItemId == 0)
                    slots++;
            }
        }

        return slots;
    }

    public static readonly InventoryType[] PlayerInventoryTypes =
    [
        InventoryType.Inventory1,
        InventoryType.Inventory2,
        InventoryType.Inventory3,
        InventoryType.Inventory4,
    ];

    /// <summary>The duty finder id of the duty the player is in, or 0 outside of one.</summary>
    public static uint CurrentDutyId
    {
        get
        {
            var gameMain = FFXIVClientStructs.FFXIV.Client.Game.GameMain.Instance();
            return gameMain == null ? 0u : (uint)gameMain->CurrentContentFinderConditionId;
        }
    }

    /// <summary>Whether the local player currently has a pet out.</summary>
    public static bool HasPet(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var player = context.ObjectTable.LocalPlayer;
        if (player is null)
            return false;

        foreach (var gameObject in EnumerateObjects(context))
        {
            if (gameObject.OwnerId != player.GameObjectId)
                continue;

            if (gameObject is Dalamud.Game.ClientState.Objects.Types.IBattleNpc battleNpc
                && battleNpc.BattleNpcKind == Dalamud.Game.ClientState.Objects.Enums.BattleNpcSubKind.Pet)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Enumerates every object currently in the object table.</summary>
    public static IEnumerable<Dalamud.Game.ClientState.Objects.Types.IGameObject> EnumerateObjects(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        for (var i = 0; i < context.ObjectTable.Length; i++)
        {
            var gameObject = context.ObjectTable[i];
            if (gameObject is not null)
                yield return gameObject;
        }
    }

    /// <summary>The node's position in add-on screen space, accumulated through its parents.</summary>
    public static Vector2 GetNodePosition(AtkResNode* node)
    {
        if (node == null)
            return Vector2.Zero;

        var position = new Vector2(node->X, node->Y);
        for (var parent = node->ParentNode; parent != null; parent = parent->ParentNode)
        {
            position *= new Vector2(parent->ScaleX, parent->ScaleY);
            position += new Vector2(parent->X, parent->Y);
        }

        return position;
    }

    /// <summary>The node's total scale, accumulated through its parents.</summary>
    public static Vector2 GetNodeScale(AtkResNode* node)
    {
        if (node == null)
            return Vector2.One;

        var scale = new Vector2(node->ScaleX, node->ScaleY);
        for (var parent = node->ParentNode; parent != null; parent = parent->ParentNode)
            scale *= new Vector2(parent->ScaleX, parent->ScaleY);

        return scale;
    }
}

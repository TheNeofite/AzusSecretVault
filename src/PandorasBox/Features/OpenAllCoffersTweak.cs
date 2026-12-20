using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Numerics;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Adds an "Open All" entry to stackable, openable inventory items.</summary>
internal sealed unsafe class OpenAllCoffersTweak : TweakDefinition
{
    public const string FeatureId = "OpenAllCoffers";

    private static readonly SeString OpenAllLabel = new SeString(new TextPayload("Open All"));

    private readonly PandoraTaskQueue _tasks;

    private Vector3 _lastPosition;
    private bool _hasLastPosition;
    private bool _isMoving;

    public OpenAllCoffersTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
        _tasks = new PandoraTaskQueue(context.PluginLog);
    }

    public override string Id => FeatureId;

    public override string Name => "Add \"Open All\" to Coffers";

    public override string Description =>
        "Adds an \"Open All\" option to the right click menu of various items that stack and can be opened from the inventory.";

    protected override void OnEnable()
    {
        Context.ContextMenu.OnMenuOpened += OnMenuOpened;
        OnCleanup(() => Context.ContextMenu.OnMenuOpened -= OnMenuOpened);
        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
    }

    protected override void OnDisable()
    {
        _tasks.Abort();
        _hasLastPosition = false;
        _isMoving = false;
    }

    private void OnFrameworkUpdate()
    {
        var player = Context.ObjectTable.LocalPlayer;
        if (player is not null)
        {
            _isMoving = _hasLastPosition && Vector3.Distance(_lastPosition, player.Position) > 0.01f;
            _lastPosition = player.Position;
            _hasLastPosition = true;
        }
        else
        {
            _isMoving = false;
        }

        _tasks.Update();
    }

    private static bool CanOpenAll(ModuleContext context, uint itemId)
    {
        if (!context.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var item))
            return false;

        return item.StackSize > 1 && item.ItemAction.RowId is 388 or 367 or 2462;
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (args.MenuType != ContextMenuType.Inventory)
            return;

        var target = (args.Target as MenuTargetInventory)?.TargetItem;
        if (target is null)
            return;

        var itemId = target.Value.ItemId;
        if (!CanOpenAll(Context, itemId))
            return;

        var menuItem = new MenuItem { Name = OpenAllLabel };
        // The original aborts this task when it cannot proceed (full inventory, endless cast);
        // a timeout keeps the queue from waiting forever.
        menuItem.OnClicked += _ => _tasks.EnqueueWithTimeout(() => OpenItem(itemId), 30_000);
        args.AddMenuItem(menuItem);
    }

    private bool? OpenItem(uint itemId)
    {
        if (!Context.IsLoggedIn)
            return true;

        if (_isMoving)
            return false;

        var manager = InventoryManager.Instance();
        if (manager == null || manager->GetInventoryItemCount(itemId) == 0)
            return true;

        if (PandoraNative.GetFreeInventorySlots() < 1)
            return false;

        if (Context.Condition[ConditionFlag.Casting])
            return false;

        var player = Context.ObjectTable.LocalPlayer;
        if (player is null)
            return false;

        if (PandoraNative.GetActionStatus(ActionType.Item, itemId, player.GameObjectId) != 0)
            return false;

        var actionManager = ActionManager.Instance();
        if (actionManager == null || actionManager->AnimationLock != 0)
            return false;

        var agent = AgentInventoryContext.Instance();
        if (agent == null)
            return false;

        agent->UseItem(itemId);
        // The timeout applies to every iteration, not only the first one: a full inventory
        // makes OpenItem return false forever.
        _tasks.EnqueueWithTimeout(() => OpenItem(itemId), 30_000);
        return true;
    }
}

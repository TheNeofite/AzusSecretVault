using AzusSecretVault.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Inventory;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// Adds a context menu entry that retrieves every materia from an inventory item.
/// Port of the upstream Retrieve All Materia tweak; the upstream task framework is replaced
/// by a small frame-driven state machine.
/// </summary>
internal sealed unsafe class RetrieveMateriaTweak : BundleTweak
{
    public const string FeatureId = "RetrieveMateria";

    private InventoryType _container;
    private ushort _slot;
    private bool _running;
    private bool _waiting;
    private bool _sawOccupied;
    private long _waitStartedAt;

    public RetrieveMateriaTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Retrieve All Materia";

    public override string Description => "Adds a context menu item that retrieves all materia from an item.";

    protected override void OnEnable()
    {
        Context.ContextMenu.OnMenuOpened += OnOpenContextMenu;
        OnCleanup(() => Context.ContextMenu.OnMenuOpened -= OnOpenContextMenu);
        OnFramework(OnFrameworkUpdate);
    }

    protected override void OnDisable()
    {
        _running = false;
        _waiting = false;
    }

    private void OnOpenContextMenu(IMenuOpenedArgs args)
    {
        if (args is not
            {
                MenuType: ContextMenuType.Inventory,
                Target: MenuTargetInventory { TargetItem: { ItemId: not 0 } item },
            })
        {
            return;
        }

        var materia = item.Materia.ToArray();
        if (materia.Length == 0 || materia.All(m => m == 0))
            return;

        var player = Context.ObjectTable.LocalPlayer;
        args.AddMenuItem(new MenuItem
        {
            PrefixChar = 'C',
            Name = "Retrieve All Materia",
            IsEnabled = player is not null && !IsPlayerBusy,
            OnClicked = _ => Start((InventoryType)(uint)item.ContainerType, (ushort)item.InventorySlot),
        });
    }

    private void Start(InventoryType container, ushort slot)
    {
        if (_running)
            return;

        _container = container;
        _slot = slot;
        _running = true;
        _waiting = false;
    }

    private void OnFrameworkUpdate()
    {
        if (!_running)
            return;

        var occupied = Context.Condition[ConditionFlag.Occupied39];
        if (_waiting)
        {
            if (occupied)
            {
                _sawOccupied = true;
                _waitStartedAt = Environment.TickCount64;
                return;
            }

            if (_sawOccupied || Environment.TickCount64 - _waitStartedAt > 1000)
            {
                _waiting = false;
                _sawOccupied = false;
            }

            return;
        }

        if (occupied)
            return;

        var manager = InventoryManager.Instance();
        var item = manager is null ? null : manager->GetInventorySlot(_container, _slot);        if (item is null)
        {
            _running = false;
            return;
        }

        var hasMateria = false;
        for (byte i = 0; i < 5; i++)
        {
            if (item->GetMateriaId(i) == 0)
                continue;

            hasMateria = true;
            break;
        }

        if (!hasMateria)
        {
            _running = false;
            return;
        }

        var framework = EventFramework.Instance();
        if (framework is null)
        {
            _running = false;
            return;
        }

        framework->MaterializeItem(item, MaterializeEntryId.Retrieve);
        _waiting = true;
        _sawOccupied = false;
        _waitStartedAt = Environment.TickCount64;
    }
}

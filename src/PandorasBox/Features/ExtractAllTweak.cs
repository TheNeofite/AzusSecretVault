using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Adds an "Extract All" button to the materia extraction window.</summary>
internal sealed unsafe class ExtractAllTweak : TweakDefinition
{
    public const string FeatureId = "ExtractAll";

    private const ushort FullSpiritbond = 10000;

    private static readonly InventoryType[][] TabInventories =
    [
        [InventoryType.EquippedItems],
        [InventoryType.ArmoryOffHand, InventoryType.ArmoryMainHand],
        [InventoryType.ArmoryHead, InventoryType.ArmoryBody, InventoryType.ArmoryHands],
        [InventoryType.ArmoryLegs, InventoryType.ArmoryFeets],
        [InventoryType.ArmoryEar, InventoryType.ArmoryNeck],
        [InventoryType.ArmoryWrist, InventoryType.ArmoryRings],
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4],
    ];

    private readonly PandoraTaskQueue _tasks;

    private bool _extracting;

    public ExtractAllTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
        _tasks = new PandoraTaskQueue(context.PluginLog);
    }

    public override string Id => FeatureId;

    public override string Name => "Extract All Materia";

    public override string Description =>
        "Adds a button to the extract materia window to start extracting all.";

    protected override void OnEnable()
    {
        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
        Track(Context.SubscribeUiDraw(DrawOverlay));
    }

    protected override void OnDisable()
    {
        _tasks.Abort();
        _extracting = false;
    }

    private void OnFrameworkUpdate() => _tasks.Update();

    private void DrawOverlay()
    {
        var addon = PandoraNative.GetAddon(Context, "Materialize");
        if (addon == null || !addon->IsVisible || !addon->IsFullyLoaded())
            return;

        var anchor = addon->GetNodeById(2);
        if (anchor == null)
            return;

        var label = _extracting ? "Extracting.\nClick to abort." : "Extract All";
        if (PandoraAddonOverlay.DrawButton(Context, "ExtractAll", addon, anchor, label, minimumSize: new System.Numerics.Vector2(110f, 32f)))
            ToggleExtract();
    }

    private void ToggleExtract()
    {
        if (!_extracting)
        {
            // Don't start a run that has nothing to do; say so instead.
            if (!HasSpiritbondedItems())
            {
                Context.ChatGui.Print("[Azu's Secret Vault] None of your gear is fully spiritbonded, so there is nothing to extract.");
                return;
            }

            _extracting = true;
            TryExtractAll();
        }
        else
        {
            Abort();
        }
    }

    private void Abort()
    {
        _extracting = false;
        _tasks.Abort();
    }

    private static bool HasSpiritbondedItems()
    {
        foreach (var tab in TabInventories)
        {
            if (CountSpiritbonded(tab) > 0)
                return true;
        }

        return false;
    }

    private static int CountSpiritbonded(InventoryType[] inventories)
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return 0;

        var count = 0;
        foreach (var type in inventories)
        {
            var container = manager->GetInventoryContainer(type);
            if (container == null)
                continue;

            for (var i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (item != null && item->ItemId != 0 && item->SpiritbondOrCollectability == FullSpiritbond)
                    count++;
            }
        }

        return count;
    }

    private void TryExtractAll()
    {
        for (var tab = 0; tab < TabInventories.Length; tab++)
        {
            var count = CountSpiritbonded(TabInventories[tab]);
            var section = tab + 1;
            for (var i = 0; i < count; i++)
            {
                // The original throttles every step: 300 ms after a tab switch, 100 ms before
                // the extract callback and 100 ms after confirming the dialog.
                _tasks.EnqueueDelay(300);
                _tasks.Enqueue(() => SwitchTabs(section));
                _tasks.EnqueueDelay(100);
                _tasks.Enqueue(GenerateAndFireCallback);
                _tasks.Enqueue(ConfirmMateriaDialog);
                _tasks.EnqueueDelay(100);
            }
        }

        _tasks.Enqueue(() =>
        {
            Abort();
            return true;
        });
    }

    private bool? SwitchTabs(int section)
    {
        if (Context.Condition[ConditionFlag.Occupied39])
            return false;

        var addon = PandoraNative.GetAddon(Context, "Materialize");
        if (addon == null || !addon->IsVisible)
            return false;

        PandoraNative.FireCallback(
            addon,
            false,
            new AtkValue { Type = AtkValueType.Int, Int = 1 },
            new AtkValue { Type = AtkValueType.Int, Int = section - 1 });
        return true;
    }

    private bool? GenerateAndFireCallback()
    {
        if (Context.Condition[ConditionFlag.Occupied39])
            return false;

        var addon = PandoraNative.GetAddon(Context, "Materialize");
        if (addon == null)
            return true;

        PandoraNative.FireCallback(
            addon,
            false,
            new AtkValue { Type = AtkValueType.Int, Int = 2 },
            new AtkValue { Type = AtkValueType.UInt, UInt = 0 });
        return true;
    }

    private bool? ConfirmMateriaDialog()
    {
        if (Context.Condition[ConditionFlag.Occupied39])
            return false;

        if (PandoraNative.GetAddon(Context, "Materialize") == null)
            return true;

        var dialog = PandoraNative.GetAddon<AddonMaterializeDialog>(Context, "MaterializeDialog");
        if (dialog == null || !dialog->AtkUnitBase.IsVisible)
            return true;

        if (dialog->YesButton is not null && dialog->YesButton->IsEnabled)
            PandoraNative.ClickButton(dialog->YesButton, &dialog->AtkUnitBase);

        return true;
    }
}

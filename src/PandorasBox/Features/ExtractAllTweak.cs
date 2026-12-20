using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Numerics;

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

    // The extraction window's tabs, in the order of its section numbers.
    private static readonly string[] SectionNames =
    [
        "Equipped", "Main Hand / Off Hand", "Head / Body / Hands", "Legs / Feet", "Ears / Neck", "Wrists / Rings", "Inventory",
    ];

    private readonly PandoraTaskQueue _tasks;

    private bool _extracting;
    private bool _progressVisible;
    private bool _finished;
    private string _statusMessage = string.Empty;
    private int _totalToExtract;
    private int _currentSection;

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
        _progressVisible = false;
        _finished = false;
    }

    private void OnFrameworkUpdate() => _tasks.Update();

    private void DrawOverlay()
    {
        var addon = PandoraNative.GetAddon(Context, "Materialize");
        if (addon != null && addon->IsVisible && addon->IsFullyLoaded())
        {
            var anchor = addon->GetNodeById(2);
            if (anchor != null)
            {
                var label = _extracting ? "Extracting.\nClick to abort." : "Extract All";
                if (PandoraAddonOverlay.DrawButton(Context, "ExtractAll", addon, anchor, label, minimumSize: new Vector2(110f, 32f)))
                    ToggleExtract();
            }
        }

        DrawProgress(addon);
    }

    private int ExtractedCount => Math.Max(0, _totalToExtract - CountAllSpiritbonded());

    private string ProgressMessage => _currentSection is >= 1 and <= 7
        ? $"Extracting: {SectionNames[_currentSection - 1]}"
        : "Materia Extraction";

    private void DrawProgress(AtkUnitBase* addon)
    {
        if (!_progressVisible)
            return;

        var scale = addon != null && addon->RootNode != null && addon->RootNode->ScaleX > 0f
            ? addon->RootNode->ScaleX
            : 1f;
        var position = addon != null && addon->RootNode != null
            ? new Vector2(addon->RootNode->ScreenX + (addon->RootNode->Width * scale) + (12f * scale), addon->RootNode->ScreenY)
            : ImGui.GetMainViewport().WorkPos + new Vector2(40f, 40f);

        ImGui.SetNextWindowPos(position, ImGuiCond.Always);
        ImGui.SetNextWindowSizeConstraints(new Vector2(280f * scale, 0f), new Vector2(280f * scale, float.MaxValue));
        if (!ImGui.Begin("Extract All##azusVaultExtractAllProgress",
                ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            ImGui.End();
            return;
        }

        try
        {
            if (_finished)
            {
                ImGui.TextUnformatted(_statusMessage);
                if (ImGui.Button("Close##extractAllClose"))
                    _progressVisible = false;
                return;
            }

            var extracted = ExtractedCount;
            var fraction = _totalToExtract > 0 ? Math.Clamp((float)extracted / _totalToExtract, 0f, 1f) : 0f;
            ImGui.ProgressBar(fraction, new Vector2(-1f, 0f), $"{extracted}/{_totalToExtract}");
            ImGui.TextUnformatted(ProgressMessage);
            if (ImGui.Button("End Extraction##extractAllAbort"))
                Abort();
        }
        finally
        {
            ImGui.End();
        }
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

            _totalToExtract = CountAllSpiritbonded();
            _currentSection = 0;
            _finished = false;
            _statusMessage = string.Empty;
            _progressVisible = true;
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
        ShowFinished("Materia extraction stopped.");
    }

    private void FinishExtracting()
    {
        _extracting = false;
        ShowFinished("Materia extraction complete.");
    }

    private void ShowFinished(string message)
    {
        _finished = true;
        _statusMessage = message;
    }

    private static int CountAllSpiritbonded()
    {
        var count = 0;
        foreach (var tab in TabInventories)
            count += CountSpiritbonded(tab);
        return count;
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
            FinishExtracting();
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

        _currentSection = section;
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

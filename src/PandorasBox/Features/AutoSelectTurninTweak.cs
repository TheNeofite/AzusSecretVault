using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using AzusSecretVault.UI;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Fills the item slots of a turn-in window and optionally hands it over.</summary>
internal sealed unsafe class AutoSelectTurninTweak : TweakDefinition
{
    public const string FeatureId = "AutoSelectTurnin";

    private readonly PandoraTaskQueue _tasks;
    private readonly List<int> _slotsFilled = [];

    public AutoSelectTurninTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
        _tasks = new PandoraTaskQueue(context.PluginLog);
    }

    public override string Id => FeatureId;

    public override string Name => "Auto-select Turn-ins";

    public override string Description =>
        "Whenever you have to select an item to turn in, it will automatically fill in the interface.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
    }

    protected override void OnDisable()
    {
        _tasks.Abort();
        _slotsFilled.Clear();
    }

    private void OnFrameworkUpdate()
    {
        var addon = PandoraNative.GetAddon<AddonRequest>(Context, "Request");
        if (addon == null || !addon->AtkUnitBase.IsVisible)
        {
            _slotsFilled.Clear();
            _tasks.Abort();
            return;
        }

        if (_tasks.IsBusy)
        {
            _tasks.Update();
            return;
        }

        for (var i = 1; i <= addon->EntryCount; i++)
        {
            if (_slotsFilled.Contains(addon->EntryCount))
                _tasks.Enqueue(() => ConfirmOrAbort(addon));

            if (_slotsFilled.Contains(i))
                return;

            var slot = i;
            _tasks.EnqueueDelay(10);
            _tasks.Enqueue(() => TryClickItem(addon, slot));
        }

        _tasks.Update();
    }

    private bool? TryClickItem(AddonRequest* addon, int slot)
    {
        if (_slotsFilled.Contains(slot))
            return true;

        var contextMenu = PandoraNative.GetAddon(Context, "ContextIconMenu");
        if (contextMenu == null || !contextMenu->IsVisible)
        {
            PandoraNative.FireCallback(
                &addon->AtkUnitBase,
                false,
                new AtkValue { Type = AtkValueType.Int, Int = 2 },
                new AtkValue { Type = AtkValueType.Int, Int = slot - 1 },
                new AtkValue { Type = AtkValueType.Int, Int = 0 },
                new AtkValue { Type = AtkValueType.Int, Int = 0 });
            return false;
        }

        PandoraNative.FireCallback(
            contextMenu,
            false,
            new AtkValue { Type = AtkValueType.Int, Int = 0 },
            new AtkValue { Type = AtkValueType.Int, Int = 0 },
            new AtkValue { Type = AtkValueType.Int, Int = 1021003 },
            new AtkValue { Type = AtkValueType.Int, Int = 0 },
            new AtkValue { Type = AtkValueType.Int, Int = 0 });
        Context.PluginLog.Debug($"Pandora's Box: filled turn-in slot {slot}.");
        _slotsFilled.Add(slot);
        return true;
    }

    private bool? ConfirmOrAbort(AddonRequest* addon)
    {
        if (!PandoraJson.Bool(Config, "AutoConfirm", false))
        {
            _tasks.Abort();
            return true;
        }

        if (addon->HandOverButton != null && addon->HandOverButton->IsEnabled)
        {
            PandoraNative.ClickButton(addon->HandOverButton, &addon->AtkUnitBase);
            return true;
        }

        return false;
    }

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 220f))
        {
            var autoConfirm = PandoraJson.Bool(Config, "AutoConfirm", false);
            if (Widgets.ToggleRow("Automatically Confirm", null, ref autoConfirm))
            {
                Config["AutoConfirm"] = autoConfirm;
                SaveConfig();
            }
        }
    }
}

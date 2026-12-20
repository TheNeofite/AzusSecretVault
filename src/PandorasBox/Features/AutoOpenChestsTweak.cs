using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using AzusSecretVault.UI;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Numerics;
using TreasureObject = FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Interacts with nearby treasure chests automatically.</summary>
internal sealed unsafe class AutoOpenChestsTweak : TweakDefinition
{
    public const string FeatureId = "AutoOpenChests";

    // "Now is not the time for that!", the reply to opening a treasure hunt coffer that is still locked.
    private const uint NotTheTimeLogMessage = 3757;

    private readonly PandoraThrottle _throttle = new();

    private ulong _lastChestId;
    private DateTime _lastChestRetryTime = DateTime.MinValue;
    private ulong _lockedChestId;
    private DateTime _lockedChestRetryTime = DateTime.MinValue;
    private DateTime _closeWindowTime = DateTime.MinValue;

    public AutoOpenChestsTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Automatically Open Chests";

    public override string Description =>
        "Walk up to a chest to automatically open it. (Does not work with Deep Dungeon chests)";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
        Context.ChatGui.LogMessage += OnLogMessage;
        OnCleanup(() => Context.ChatGui.LogMessage -= OnLogMessage);
    }

    protected override void OnDisable()
    {
        _throttle.Clear();
        _lastChestId = 0;
        _lockedChestId = 0;
    }

    private void OnLogMessage(ILogMessage message)
    {
        // The message is generic, so only count it when it follows one of our own attempts.
        if (message.LogMessageId != NotTheTimeLogMessage)
            return;
        if (_lastChestId == 0 || DateTime.Now > _lastChestRetryTime)
            return;

        _lockedChestId = _lastChestId;
        _lockedChestRetryTime = DateTime.Now.AddSeconds(30);
    }

    private bool IsLockedOut(ulong chestId, TreasureObject* chest)
    {
        var inCombat = Context.Condition[ConditionFlag.InCombat];

        // A treasure hunt coffer cannot be looted until the fight it started is over.
        if (inCombat && chest->CofferKind == TreasureObject.TreasureKind.TreasureHunt)
            return true;

        return chestId == _lockedChestId && (inCombat || DateTime.Now < _lockedChestRetryTime);
    }

    private void OnFrameworkUpdate()
    {
        CloseWindow();

        if (!_throttle.Throttle("ChestThrottle", 200))
            return;

        if (Context.Condition[ConditionFlag.BetweenAreas])
            return;

        if (!PandoraJson.Bool(Config, "OpenInHighEndDuty", false)
            && Context.DataManager.GetExcelSheet<ContentFinderCondition>().TryGetRow(
                PandoraNative.CurrentDutyId,
                out var contentFinderInfo)
            && contentFinderInfo.HighEndDuty)
        {
            return;
        }

        var player = Context.ObjectTable.LocalPlayer;
        if (player is null)
            return;

        IGameObject? treasure = null;
        foreach (var candidate in PandoraNative.EnumerateObjects(Context))
        {
            if (candidate.ObjectKind != ObjectKind.Treasure)
                continue;
            if (Vector3.Distance(player.Position, candidate.Position) > 2f)
                continue;

            var gameObject = (GameObject*)candidate.Address;
            if (!gameObject->GetIsTargetable())
                continue;
            if (candidate.GameObjectId == _lastChestId && DateTime.Now < _lastChestRetryTime)
                continue;

            if (IsBeingLooted(candidate.GameObjectId))
                continue;

            var chest = (TreasureObject*)gameObject;
            if (chest->Flags.HasFlag(TreasureObject.TreasureFlags.Opened)
                || chest->Flags.HasFlag(TreasureObject.TreasureFlags.FadedOut))
            {
                continue;
            }

            if (IsLockedOut(candidate.GameObjectId, chest))
                continue;

            treasure = candidate;
            break;
        }

        if (treasure is null)
            return;

        try
        {
            _lastChestId = treasure.GameObjectId;
            _lastChestRetryTime = DateTime.Now.AddSeconds(3);
            TargetSystem.Instance()->InteractWithObject((GameObject*)treasure.Address);
            if (PandoraJson.Bool(Config, "CloseLootWindow", false))
                _closeWindowTime = DateTime.Now.AddSeconds(0.5);
        }
#pragma warning disable CA1031 // A failed interaction must not break the module's frame update.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "Failed to open the chest!");
        }
#pragma warning restore CA1031
    }

    private static bool IsBeingLooted(ulong gameObjectId)
    {
        var loot = Loot.Instance();
        if (loot == null)
            return false;

        foreach (var item in loot->Items)
        {
            if (item.ChestObjectId == gameObjectId)
                return true;
        }

        return false;
    }

    private void CloseWindow()
    {
        if (_closeWindowTime < DateTime.Now)
            return;

        var window = PandoraNative.GetAddon(Context, "NeedGreed");
        if (window == null || !window->IsVisible)
            return;

        window->Close(true);
    }

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 220f))
        {
            DrawToggle("Immediately Close Loot Window After Opening", "CloseLootWindow", false);
            DrawToggle("Open Chests in High End Duties", "OpenInHighEndDuty", false);
        }
    }

    private void DrawToggle(string label, string key, bool fallback)
    {
        var value = PandoraJson.Bool(Config, key, fallback);
        if (!Widgets.ToggleRow(label, null, ref value))
            return;

        Config[key] = value;
        SaveConfig();
    }
}

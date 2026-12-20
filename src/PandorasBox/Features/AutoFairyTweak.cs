using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Summons the fairy or carbuncle after a job change, a duty start or a respawn.</summary>
internal sealed class AutoFairyTweak : TweakDefinition
{
    public const string FeatureId = "AutoFairy";

    private const uint SummonCarbuncleAction = 25798;
    private const uint SummonFairyAction = 17215;
    private const uint AutoAttackAction = 7;

    private readonly PandoraTaskQueue _tasks;

    private uint _lastJobId;

    public AutoFairyTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
        _tasks = new PandoraTaskQueue(context.PluginLog);
    }

    public override string Id => FeatureId;

    public override string Name => "Auto-Summon Fairy/Carbuncle";

    public override string Description =>
        "Automatically summons your Fairy or Carbuncle upon switching to SCH or SMN respectively.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
        Track(Context.SubscribeTerritoryChanged(OnTerritoryChanged));
        Track(Context.SubscribeConditionChange(OnConditionChange));
    }

    protected override void OnDisable()
    {
        _tasks.Abort();
        _lastJobId = 0;
    }

    private void OnFrameworkUpdate()
    {
        _tasks.Update();

        var player = Context.ObjectTable.LocalPlayer;
        if (player is null)
            return;

        var jobId = player.ClassJob.RowId;
        if (jobId == _lastJobId)
            return;

        _lastJobId = jobId;
        if (PandoraJson.Bool(Config, "OnJobChange", true))
            RunFeature(jobId);
    }

    private void OnTerritoryChanged(uint territory)
    {
        if (!PandoraJson.Bool(Config, "DutyStart", false))
            return;

        if (PandoraNative.CurrentDutyId == 0)
            return;

        _tasks.Enqueue(() => !Context.Condition[ConditionFlag.BetweenAreas]);
        _tasks.Enqueue(() => PandoraNative.GetActionStatus(ActionType.Action, AutoAttackAction) == 0);
        _tasks.EnqueueDelay(ThrottleMilliseconds());
        _tasks.EnqueueWithTimeout(() => TrySummon(Context.ObjectTable.LocalPlayer?.ClassJob.RowId), 5000);
    }

    private void OnConditionChange(ConditionFlag flag, bool value)
    {
        if (!PandoraJson.Bool(Config, "OnRespawn", false))
            return;

        if (flag != ConditionFlag.Unconscious || value || Context.Condition[ConditionFlag.InCombat])
            return;

        _tasks.Enqueue(() => !Context.Condition[ConditionFlag.Unconscious]);
        _tasks.Enqueue(() => !Context.Condition[ConditionFlag.BetweenAreas]);
        _tasks.Enqueue(() => PandoraNative.GetActionStatus(ActionType.Action, AutoAttackAction) == 0);
        _tasks.EnqueueDelay(2500);
        _tasks.EnqueueDelay(ThrottleMilliseconds());
        _tasks.EnqueueWithTimeout(() => TrySummon(Context.ObjectTable.LocalPlayer?.ClassJob.RowId), 5000);
    }

    private void RunFeature(uint? jobId)
    {
        if (Context.Condition[ConditionFlag.BetweenAreas])
            return;

        if (jobId is not (26 or 27 or 28))
            return;

        _tasks.EnqueueDelay(ThrottleMilliseconds());
        _tasks.EnqueueWithTimeout(() => TrySummon(jobId), 5000);
    }

    private int ThrottleMilliseconds()
        => (int)(PandoraJson.Float(Config, "ThrottleF", 0.1f) * 1000f);

    private bool TrySummon(uint? jobId)
    {
        if (PandoraNative.HasPet(Context))
            return true;

        if (jobId is 26 or 27)
        {
            if (PandoraNative.GetActionStatus(ActionType.Action, SummonCarbuncleAction) != 0)
                return false;

            PandoraNative.TryUseAction(ActionType.Action, SummonCarbuncleAction);
            return true;
        }

        if (jobId is 28)
        {
            if (PandoraNative.GetActionStatus(ActionType.Action, SummonFairyAction) != 0)
                return false;

            PandoraNative.TryUseAction(ActionType.Action, SummonFairyAction);
        }

        return true;
    }

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 220f))
        {
            Widgets.Row("Set delay (seconds)", null, () =>
            {
                var value = PandoraJson.Float(Config, "ThrottleF", 0.1f);
                if (ImGui.DragFloat("##ThrottleF", ref value, 0.1f, 0.1f, 10f, "%.1f"))
                {
                    Config["ThrottleF"] = value;
                    SaveConfig();
                }
            });

            DrawToggle("Trigger at Duty Start", "DutyStart", false);
            DrawToggle("Trigger on Respawn", "OnRespawn", false);
            DrawToggle("Trigger on Job Change", "OnJobChange", true);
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

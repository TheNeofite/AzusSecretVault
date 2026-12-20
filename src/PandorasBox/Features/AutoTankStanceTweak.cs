using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Activates a tank's stance after a job change, a duty start or the main tank's death.</summary>
internal sealed unsafe class AutoTankStanceTweak : TweakDefinition
{
    public const string FeatureId = "AutoTankStance";

    private static readonly uint[] Stances = [79, 91, 743, 1833];

    private readonly PandoraTaskQueue _tasks;
    private readonly PandoraThrottle _throttle = new();

    private uint _lastJobId;
    private byte _lastLevel;
    private uint _mainTank;

    public AutoTankStanceTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
        _tasks = new PandoraTaskQueue(context.PluginLog);
    }

    public override string Id => FeatureId;

    public override string Name => "Auto-Tank Stance";

    public override string Description =>
        "Activates your tank stance automatically upon job switching or entering a dungeon.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
        Track(Context.SubscribeConditionChange(OnConditionChange));
    }

    protected override void OnDisable()
    {
        _tasks.Abort();
        _mainTank = 0;
        _lastJobId = 0;
        _lastLevel = 0;
    }

    private void OnConditionChange(ConditionFlag flag, bool value)
    {
        if (flag != ConditionFlag.BoundByDuty || !value)
            return;

        if (HasStance(Context) || PandoraNative.CurrentDutyId == 0)
            return;

        QueueAttempt();
    }

    private void OnFrameworkUpdate()
    {
        _tasks.Update();

        var player = Context.ObjectTable.LocalPlayer;
        if (player is null)
            return;

        var jobId = player.ClassJob.RowId;
        if (jobId != _lastJobId)
        {
            _lastJobId = jobId;
            if (!HasStance(Context, jobId))
            {
                Context.PluginLog.Debug($"[AutoTankStance] Job change to {jobId}; queueing stance.");
                QueueAttempt();
            }
        }

        var level = player.Level;
        if (level != _lastLevel)
        {
            _lastLevel = level;
            if (PandoraJson.Bool(Config, "ActivateInFate", false)
                && FateManager.Instance() is not null
                && FateManager.Instance()->CurrentFate is not null
                && !HasStance(Context))
            {
                QueueAttempt();
            }
        }

        CheckParty(player.GameObjectId);
    }

    private void CheckParty(ulong localEntityId)
    {
        if (Context.Condition[ConditionFlag.BetweenAreas])
            return;

        var members = PandoraParty.Members();
        if (members.Count == 0)
        {
            _mainTank = 0;
            return;
        }

        _mainTank = 0;
        if (PandoraJson.Bool(Config, "ActivateOnDeath", false))
        {
            foreach (var member in members)
            {
                if (member.EntityId == localEntityId)
                    continue;
                if (!PandoraParty.HasAnyStatus(Context, member.EntityId, Stances))
                    continue;

                _mainTank = member.EntityId;
                break;
            }
        }

        if (_mainTank == 0)
            return;

        if (!PandoraParty.IsDead(Context, _mainTank) || HasStance(Context))
            return;

        if (_throttle.Throttle("MainTankDeath", 3000))
            QueueAttempt();
    }

    /// <summary>
    /// Queues one bounded attempt, like the working Auto-Fairy: a delay, then a retried step
    /// that is dropped after a timeout instead of blocking the queue forever.
    /// </summary>
    private void QueueAttempt()
    {
        _tasks.EnqueueDelay(ThrottleMilliseconds());
        _tasks.EnqueueWithTimeout(() => TryEnableStance(), 5000);
    }

    private bool TryEnableStance()
    {
        var player = Context.ObjectTable.LocalPlayer;
        if (player is null)
            return true;

        var jobId = player.ClassJob.RowId;
        var hasStance = HasStance(Context);
        var members = PandoraParty.Members();
        var memberCount = PandoraParty.MemberCount();
        var maxParty = PandoraJson.Int(Config, "MaxParty", 1);
        var action = StanceAction(jobId);
        var status = action == 0 ? 0 : PandoraNative.GetActionStatus(ActionType.Action, action);

        Context.PluginLog.Debug(
            $"[AutoTankStance] Try: job={jobId} tank={PandoraParty.IsTankJob(jobId)} stance={hasStance} "
            + $"party={memberCount} listed={members.Count}/{maxParty} action={action} status={status} "
            + $"betweenAreas={Context.Condition[ConditionFlag.BetweenAreas]} "
            + $"cutscene={Context.Condition[ConditionFlag.OccupiedInCutSceneEvent]}");

        if (!PandoraParty.IsTankJob(jobId) || hasStance || action == 0)
            return true;

        if (PandoraJson.Bool(Config, "OnlyInDuty", false) && PandoraNative.CurrentDutyId == 0)
            return true;

        if (Context.Condition[ConditionFlag.BetweenAreas]
            || Context.Condition[ConditionFlag.OccupiedInCutSceneEvent])
        {
            return false;
        }

        if (memberCount > maxParty)
            return true;

        if (PandoraJson.Bool(Config, "NoOtherTanks", false)
            && members.Any(member =>
                member.EntityId != player.GameObjectId
                && PandoraParty.HasAnyStatus(Context, member.EntityId, Stances)))
        {
            return true;
        }

        if (status != 0)
            return false;

        Context.PluginLog.Debug($"[AutoTankStance] Using stance action {action}.");
        PandoraNative.TryUseAction(ActionType.Action, action);
        return true;
    }

    private int ThrottleMilliseconds()
        => (int)(PandoraJson.Float(Config, "Throttle", 0.1f) * 1000f);

    private static bool HasStance(ModuleContext context, uint classJobId = 0)
    {
        var player = context.ObjectTable.LocalPlayer;
        if (player is null)
            return false;

        var jobId = classJobId == 0 ? player.ClassJob.RowId : classJobId;
        var stance = StanceStatus(jobId);
        if (stance == 0)
            return true;

        // Read the local player's own status list; a party snapshot can lag behind.
        var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara*)player.Address;
        foreach (var status in character->StatusManager.Status)
        {
            if (status.StatusId == stance)
                return true;
        }

        return false;
    }

    private static uint StanceStatus(uint classJobId) => classJobId switch
    {
        1 or 19 => 79,
        3 or 21 => 91,
        32 => 743,
        37 => 1833,
        _ => 0,
    };

    private static uint StanceAction(uint classJobId) => classJobId switch
    {
        1 or 19 => 28,
        3 or 21 => 48,
        32 => 3629,
        37 => 16142,
        _ => 0,
    };

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 220f))
        {
            Widgets.Row("Set delay (seconds)", null, () =>
            {
                var value = PandoraJson.Float(Config, "Throttle", 0.1f);
                if (ImGui.DragFloat("##Throttle", ref value, 0.1f, 0.1f, 10f, "%.1f"))
                {
                    Config["Throttle"] = value;
                    SaveConfig();
                }
            });

            Widgets.Row("Activate when party size is less than or equal to", null, () =>
            {
                var value = PandoraJson.Int(Config, "MaxParty", 1);
                if (ImGui.SliderInt("##MaxParty", ref value, 1, 8))
                {
                    Config["MaxParty"] = value;
                    SaveConfig();
                }
            });

            DrawToggle("Function only in a duty", "OnlyInDuty", false);
            DrawToggle("Activate if main tank dies (respects party size option)", "ActivateOnDeath", false);
            DrawToggle("Only activate on entrance if no other tank has stance", "NoOtherTanks", false);
            DrawToggle("Activate when synced to a fate", "ActivateInFate", false);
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

using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Gives the end-of-duty commendation to a party member automatically.</summary>
internal sealed unsafe class AutoVoteMvpTweak : TweakDefinition
{
    public const string FeatureId = "AutoVoteMvp";

    // The commendation windows are only pickers: both end in the same call with the chosen
    // player's content id. The duty's director holds who can be voted for.
    private const string VoteSignature =
        "48 89 5C 24 ?? 57 48 83 EC 20 48 8B F9 E8 ?? ?? ?? ?? 48 8B C8 E8 ?? ?? ?? ?? 48 8B D8 48 85 C0 74 ?? 48 8B C8";
    private const string GetCandidatesSignature =
        "48 89 5C 24 ?? 57 48 83 EC 20 8B DA 48 8B F9 E8 ?? ?? ?? ?? 48 8B C8 E8 ?? ?? ?? ?? 48 85 C0 75";
    private const int MaxCandidates = 7;

    // Does nothing unless voting is open and the content id is one of the director's candidates.
    private delegate* unmanaged<ulong, byte> _vote;
    // Fills the buffer with the content ids that can still be voted for.
    private delegate* unmanaged<ulong*, uint, uint> _getCandidates;

    private readonly Dictionary<uint, int> _deathTracker = [];
    private readonly HashSet<uint> _deadPlayers = [];
    private readonly PandoraThrottle _throttle = new();

    public AutoVoteMvpTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Auto-Commendation after Duty";

    public override string Description =>
        "Automatically give a commendation to a random player in your party at the end of a duty.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        if (Context.SigScanner.TryScanText(VoteSignature, out var voteAddress)
            && Context.SigScanner.TryScanText(GetCandidatesSignature, out var candidatesAddress))
        {
            _vote = (delegate* unmanaged<ulong, byte>)voteAddress;
            _getCandidates = (delegate* unmanaged<ulong*, uint, uint>)candidatesAddress;
        }
        else
        {
            _vote = null;
            _getCandidates = null;
            Context.PluginLog.Error(
                "AutoVoteMvp: could not find the commendation functions, so no commendations will be given.");
        }

        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
    }

    protected override void OnDisable()
    {
        _vote = null;
        _getCandidates = null;
        _deathTracker.Clear();
        _deadPlayers.Clear();
        _throttle.Clear();
    }

    private void OnFrameworkUpdate()
    {
        if (Context.IsPvP)
            return;

        var player = Context.ObjectTable.LocalPlayer;
        if (player is null)
            return;

        CheckForDeadPartyMembers();

        if (!_throttle.Throttle("AutoVoteMvp", 500))
            return;

        try
        {
            TryVote();
        }
#pragma warning disable CA1031 // A failing vote lookup must not break the module's frame update.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "AutoVoteMvp: failed to vote.");
        }
#pragma warning restore CA1031
    }

    private void CheckForDeadPartyMembers()
    {
        var members = PandoraParty.Members();
        if (members.Count == 0)
        {
            _deathTracker.Clear();
            _deadPlayers.Clear();
            return;
        }

        var local = Context.ObjectTable.LocalPlayer;
        if (PandoraJson.Bool(Config, "ResetOnWipe", false)
            && members.All(member => PandoraParty.IsDead(Context, member.EntityId)))
        {
            _deathTracker.Clear();
        }

        foreach (var member in members)
        {
            if (member.EntityId == local?.EntityId)
                continue;

            if (PandoraParty.IsDead(Context, member.EntityId))
            {
                if (!_deadPlayers.Add(member.EntityId))
                    continue;

                _deathTracker[member.EntityId] =
                    _deathTracker.TryGetValue(member.EntityId, out var deaths) ? deaths + 1 : 1;
            }
            else
            {
                _deadPlayers.Remove(member.EntityId);
            }
        }
    }

    private void TryVote()
    {
        if (_vote == null || _getCandidates == null)
            return;

        var candidates = GetCandidates();
        if (candidates.Count == 0)
            return;

        var target = ChoosePlayer(candidates);
        if (target is null)
            return;

        _vote(target.Value.ContentId);

        // A vote that went through clears the director's candidates; if they are still there
        // it wasn't accepted yet, and the next pass tries again.
        if (GetCandidates().Count != 0)
            return;

        Context.PluginLog.Debug($"Commended {target.Value.Name}");
        if (!PandoraJson.Bool(Config, "HideChat", false))
        {
            var message = new SeString(
                new TextPayload("Commend given to "),
                new PlayerPayload(target.Value.Name, target.Value.HomeWorld));
            Context.ChatGui.Print(message);
        }
    }

    private List<ulong> GetCandidates()
    {
        var buffer = stackalloc ulong[MaxCandidates];
        var count = Math.Min(_getCandidates(buffer, MaxCandidates), MaxCandidates);
        var candidates = new List<ulong>((int)count);
        for (var i = 0; i < count; i++)
        {
            if (buffer[i] != 0)
                candidates.Add(buffer[i]);
        }

        return candidates;
    }

    private PandoraPartyMember? ChoosePlayer(List<ulong> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var local = Context.ObjectTable.LocalPlayer;
        var list = PandoraParty.Members()
            .Where(member => member.EntityId != local?.EntityId && candidates.Contains(member.ContentId))
            .ToList();

        if (PandoraJson.Bool(Config, "ExcludeDeaths", false))
        {
            var howManyDeaths = PandoraJson.Int(Config, "HowManyDeaths", 1);
            list.RemoveAll(member =>
                _deathTracker.TryGetValue(member.EntityId, out var deaths) && deaths >= howManyDeaths);
        }

        if (list.Count == 0)
            return null;

        var tanks = list.Where(member => PandoraParty.IsTankJob(member.ClassJobId)).ToList();
        var healers = list.Where(member => IsHealerJob(member.ClassJobId)).ToList();
        var dps = list.Where(member =>
            !PandoraParty.IsTankJob(member.ClassJobId) && !IsHealerJob(member.ClassJobId)).ToList();

        List<PandoraPartyMember>[] order = PandoraJson.Int(Config, "Priority", 0) switch
        {
            0 => [tanks, healers, dps, list],
            1 => [healers, tanks, dps, list],
            2 => [dps, tanks, healers, list],
            _ => [list],
        };

        var chosen = order.First(group => group.Count > 0);
#pragma warning disable CA5394 // Picking a random commender is not a security decision.
        return chosen[Random.Shared.Next(chosen.Count)];
#pragma warning restore CA5394
    }

    private static bool IsHealerJob(uint classJobId) => classJobId is 6 or 24 or 28 or 33 or 40;

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 240f))
        {
            var priority = PandoraJson.Int(Config, "Priority", 0);
            Widgets.Row("Vote priority", null, () =>
            {
                var value = priority;
                if (ImGui.RadioButton("Tank##priority", value == 0)) value = 0;
                ImGui.SameLine();
                if (ImGui.RadioButton("Healer##priority", value == 1)) value = 1;
                ImGui.SameLine();
                if (ImGui.RadioButton("DPS##priority", value == 2)) value = 2;
                ImGui.SameLine();
                if (ImGui.RadioButton("None##priority", value == 3)) value = 3;

                if (value == priority)
                    return;

                Config["Priority"] = value;
                SaveConfig();
            }, 260f);

            DrawToggle("Hide chat message", "HideChat", false);
            DrawToggle("Exclude party members that die", "ExcludeDeaths", false);

            if (!PandoraJson.Bool(Config, "ExcludeDeaths", false))
                return;

            Widgets.Row("How many times?", null, () =>
            {
                var value = PandoraJson.Int(Config, "HowManyDeaths", 1);
                if (ImGui.DragInt("##HowManyDeaths", ref value, 1f, 1, 100))
                {
                    Config["HowManyDeaths"] = value;
                    SaveConfig();
                }
            });

            DrawToggle("Reset death tracker on wipe", "ResetOnWipe", false);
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

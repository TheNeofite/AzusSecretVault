using AzusSecretVault.Core;
using clib.Extensions;
using clib.Services;
using clib.TaskSystem;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace AzusSecretVault.FateToolkit;

#pragma warning disable CA2007 // clib task continuations must stay on the framework thread.
#pragma warning disable CA1031 // A failing FATE helper must be logged and must not end the task.

/// <summary>
/// The optional clib-backed FATE grind. It reuses clib's task engine for frame-safe waiting,
/// navmesh movement, teleporting and NPC interaction, while the FATE selection stays with the
/// module's own tracker and filters.
/// </summary>
internal sealed class FateClibTask : TaskBase
{
    private readonly FateToolkitGrind _owner;
    private readonly FateToolkitSettings _settings;
    private readonly FateToolkitIpc _ipc;
    private readonly Func<uint, string> _nameLookup;

    public FateClibTask(
        FateToolkitGrind owner,
        FateToolkitSettings settings,
        FateToolkitIpc ipc,
        Func<uint, string> nameLookup)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(ipc);
        ArgumentNullException.ThrowIfNull(nameLookup);

        _owner = owner;
        _settings = settings;
        _ipc = ipc;
        _nameLookup = nameLookup;
    }

    public override string Name => "Fate Tool Kit";

    protected override async Task Execute()
    {
        while (!CancelToken.IsCancellationRequested && _owner.Running)
        {
            var player = IObjectTable.Get().LocalPlayer;
            if (player is null)
            {
                await NextFrame();
                continue;
            }

            var current = GetCurrentFate(_nameLookup);
            if (current is { } engaged && engaged.Progress < 100)
            {
                _owner.SetState("Engaging FATE");
                _owner.UpdateEngagement();
                _owner.EngageBossMod();
                await NextFrame();
                continue;
            }

            _owner.ReleaseBossMod();

            if (_owner.PendingStopWhenSafe && !ICondition.Get()[ConditionFlag.InCombat])
            {
                _owner.StopFromTask();
                return;
            }

            var hasTwist = FateTracker.HasTwistOfFate(player);
            var next = SelectNextFate(_settings, _nameLookup, player.Position, hasTwist);
            if (next.Id == 0)
            {
                await HandleNoFates();
                continue;
            }

            if (_owner.TryStartObstacleMap(next) && !_owner.UpdateObstacleMap())
            {
                await NextFrame();
                continue;
            }

            if (next.State == FatePhase.Preparing && await TryActivateFate(next))
                continue;

            if (!_ipc.NavmeshAvailable)
            {
                _owner.SetState("vnavmesh not available");
                await NextFrame(30);
                continue;
            }

            try
            {
                _owner.SetState($"Moving to FATE {next.Id}");
                await MoveTo(
                    next.Position,
                    MovementConfig.Everything.WithTolerance(3f),
                    allowTeleportIfFaster: false,
                    stopCondition: () => !IsFateStillWanted(next.Id, _settings, _nameLookup));
            }
            catch (Exception ex)
            {
                _owner.SetState("Pathfinding failed");
                Warning($"Pathfinding to FATE {next.Id} failed: {ex.Message}");
            }

            await NextFrame();
        }
    }

    private static unsafe FateSnapshot? GetCurrentFate(Func<uint, string> nameLookup)
        => FateTracker.Current(FateManager.Instance(), nameLookup);

    private static unsafe FateSnapshot SelectNextFate(
        FateToolkitSettings settings,
        Func<uint, string> nameLookup,
        Vector3 playerPosition,
        bool hasTwist)
    {
        var eligible = FateTracker.Enumerate(FateManager.Instance(), nameLookup)
            .Where(fate => FateTracker.IsEligible(fate, settings));
        return FateTracker.ApplySortOrder(eligible, settings.SortOrder, playerPosition, hasTwist)
            .FirstOrDefault();
    }

    private static unsafe bool IsFateStillWanted(
        uint fateId,
        FateToolkitSettings settings,
        Func<uint, string> nameLookup)
    {
        var fate = FateTracker.Enumerate(FateManager.Instance(), nameLookup)
            .FirstOrDefault(candidate => candidate.Id == fateId);
        return fate.Id != 0 && FateTracker.IsEligible(fate, settings);
    }

    private static unsafe uint GetMotivationNpcId(uint fateId)
    {
        var context = FateManager.Instance()->GetFateById((ushort)fateId);
        return context is null ? 0 : context->MotivationNpc;
    }

    private static unsafe bool FateIsActiveOrRunning(uint fateId)
    {
        if (FateManager.Instance()->CurrentFate is not null)
            return true;

        var context = FateManager.Instance()->GetFateById((ushort)fateId);
        return context is not null && context->State == FateState.Running;
    }

    private async Task<bool> TryActivateFate(FateSnapshot fate)
    {
        var npcId = GetMotivationNpcId(fate.Id);
        if (npcId is 0 or 0xE0000000)
            return false;

        var npc = IObjectTable.Get().FirstOrDefault(obj => obj.EntityId == npcId);
        if (npc is null)
            return false;

        try
        {
            if (!npc.IsInInteractRange())
            {
                if (!_ipc.NavmeshAvailable)
                    return false;

                _owner.SetState("Moving to FATE NPC");
                await MoveTo(npc.Position, MovementConfig.InteractRange.WithOptions(MovementOptions.Current));
            }

            _owner.SetState("Activating FATE");
            await InteractWith(
                npc,
                () => FateIsActiveOrRunning(fate.Id),
                skip: UiSkipOptions.Talk | UiSkipOptions.YesNo);
            return true;
        }
        catch (Exception ex)
        {
            Warning($"Could not activate FATE {fate.Id}: {ex.Message}");
            return false;
        }
    }

    private async Task HandleNoFates()
    {
        if (_owner.PendingStopWhenSafe)
        {
            _owner.StopFromTask();
            return;
        }

        if (_settings.SwapZones
            && !ICondition.Get()[ConditionFlag.InCombat]
            && !ICondition.Get()[ConditionFlag.BoundByDuty]
            && _owner.GetSwapZone() is { } zone
            && zone != IClientState.Get().TerritoryType)
        {
            _owner.SetState("Swapping zones");
            try
            {
                await TeleportTo(zone, Vector3.Zero);
            }
            catch (Exception ex)
            {
                Warning($"Could not teleport to zone {zone}: {ex.Message}");
            }

            return;
        }

        _owner.SetState("Waiting for FATEs");
        await NextFrame(60);
    }
}

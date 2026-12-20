using clib.Services;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Network;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Threading.Tasks;

namespace clib.TaskSystem;

[Flags]
public enum MovementOptions {
    None = 0,
    Mount = 1 << 0,
    Fly = 1 << 1,
    Dismount = 1 << 2,
}

public enum PathingStrategy {
    Auto = 0,
    Navmesh = 1,
    Direct = 2,
}

public static class MovementOptionsExtensions {
    extension(MovementOptions) {
        public static MovementOptions Current {
            get {
                if (IObjectTable.Get().LocalPlayer.InFlight)
                    return MovementOptions.Mount | MovementOptions.Fly | MovementOptions.Dismount;
                if (IObjectTable.Get().LocalPlayer.Mounted)
                    return MovementOptions.Mount | MovementOptions.Dismount;
                return MovementOptions.None;
            }
        }
    }
}

public readonly record struct MovementConfig(float? Tolerance, MovementOptions Movement, PathingStrategy Pathing) {
    public static MovementConfig Default => new(null, MovementOptions.None, PathingStrategy.Auto);
    public static MovementConfig Everything => new(null, MovementOptions.Mount | MovementOptions.Fly | MovementOptions.Dismount, PathingStrategy.Auto);
    public static MovementConfig GroundMove => new(null, MovementOptions.Mount | MovementOptions.Dismount, PathingStrategy.Auto);
    public static MovementConfig InteractRange => new(3, MovementOptions.None, PathingStrategy.Auto);

    public MovementConfig WithTolerance(float? tolerance) => this with { Tolerance = tolerance };
    public MovementConfig WithTolerance(InteractRange range) => this with { Tolerance = range.MaxDistance };
    public MovementConfig WithOptions(MovementOptions movement) => this with { Movement = movement };
    public MovementConfig WithStrategy(PathingStrategy pathing) => this with { Pathing = pathing };
}

public readonly record struct InteractRange(float MaxDistance, float MaxUpDistance) {
    public static InteractRange Aetheryte => new(8.5f, float.MaxValue);
    public static InteractRange GatheringPoint => new(3, 3);
    public static InteractRange EventObj => new(2.1f, float.MaxValue);
}

[Flags]
public enum UiSkipOptions {
    None = 0,
    Talk = 1 << 0,
    YesNo = 1 << 1,
    Request = 1 << 2,
}

public abstract class TaskBase : AutoTask {
    private readonly OverrideMovement movement = new();
    private static IPlayerCharacter? Player => IObjectTable.Get().LocalPlayer;

    private sealed class LambdaTaskBase(Func<TaskBase, Task> execute, string? scope) : TaskBase {
        public override string Name => scope ?? "Task";
        protected override Task Execute() {
            using var scope = BeginScope(Name);
            return execute(this);
        }
    }

    public static TaskBase From(Func<TaskBase, Task> execute, string? name = null) => new LambdaTaskBase(execute, name);

    protected TaskBase() {
        RegisterCleanup(movement);
    }

    public async Task MoveToFlag(MovementConfig config, bool allowTeleportIfFaster = true, Func<bool>? stopCondition = null, Func<Task>? onStopReached = null) {
        using var scope = BeginScope("MoveToFlag");
        if (FlagMapMarker.Get() is not { } flag) {
            Error($"No flag set!");
            return;
        }
        var destination = flag.Position.ToVector3();
        var teleportTerritoryId = flag.TerritoryId;
        var teleportDestination = destination;
        if (flag.TerritoryId == 886) {
            teleportTerritoryId = 418;
            teleportDestination = Coords.AetherytePosition(70);
        }
        await TeleportTo(teleportTerritoryId, teleportDestination);
        await UseAethernet(flag.TerritoryId, destination);
        ErrorIf(IClientState.Get().TerritoryType != flag.TerritoryId, $"Failed to reach flag territory (exp: {flag.TerritoryId}, act: {IClientState.Get().TerritoryType})");
        await NavmeshReady();
        if (Svc.Navmesh.FlagToPoint() is not { } pof) {
            Error($"Unable to convert flag to point on floor");
            return;
        }
        await MoveTo(pof, config, allowTeleportIfFaster, stopCondition, onStopReached);
    }

    public async Task MoveTo(uint territoryId, Vector3 dest, MovementConfig config, bool allowTeleportIfFaster = true, Func<bool>? stopCondition = null, Func<Task>? onStopReached = null, bool allowAethernetWithinTerritory = true) {
        using var scope = BeginScope("MoveToCmb");
        var teleportTerritoryId = territoryId;
        var teleportDestination = dest;
        if (territoryId == 886) {
            teleportTerritoryId = 418;
            teleportDestination = Coords.AetherytePosition(70);
        }
        await TeleportTo(teleportTerritoryId, teleportDestination);
        await UseAethernet(territoryId, dest);
        ErrorIf(IClientState.Get().TerritoryType != territoryId, $"Failed to reach territory (exp: {territoryId}, act: {IClientState.Get().TerritoryType})");
        await MoveTo(dest, config, allowTeleportIfFaster, stopCondition, onStopReached, allowAethernet: allowAethernetWithinTerritory);
        await NavmeshReady();
    }

    public async Task MoveTo(Vector3 dest, MovementConfig config, bool allowTeleportIfFaster = true, Func<bool>? stopCondition = null, Func<Task>? onStopReached = null, bool allowAethernet = true)
        => await MoveTo(dest, config, allowTeleportIfFaster, stopCondition, onStopReached, allowAethernet, throwOnFailure: true);

    public Task<bool> TryMoveTo(Vector3 dest, MovementConfig config, bool allowTeleportIfFaster = true, Func<bool>? stopCondition = null, Func<Task>? onStopReached = null, bool allowAethernet = true)
        => MoveTo(dest, config, allowTeleportIfFaster, stopCondition, onStopReached, allowAethernet, throwOnFailure: false);

    private async Task<bool> MoveTo(Vector3 dest, MovementConfig config, bool allowTeleportIfFaster, Func<bool>? stopCondition, Func<Task>? onStopReached, bool allowAethernet, bool throwOnFailure) {
        using var scope = BeginScope(throwOnFailure ? "MoveTo" : "TryMoveTo");
        await WaitUntil(() => Player.Available, "WaitingForPlayer");
        var tolerance = Math.Max(config.Tolerance ?? 0, Svc.Navmesh.GetTolerance());
        if (Player.WithinRange(dest, tolerance))
            return true;

        if (allowTeleportIfFaster && Coords.IsTeleportingFaster(dest)) {
            await TeleportTo(IClientState.Get().TerritoryType, dest, allowSameZoneTeleport: true);
            await WaitWhile(() => Player.IsBusy, "WaitForAvailable");
        }

        if (allowAethernet)
            await UseAethernet(IClientState.Get().TerritoryType, dest);

        if (config.Movement.HasFlag(MovementOptions.Mount) || config.Movement.HasFlag(MovementOptions.Fly))
            await Mount();

        if (config.Pathing == PathingStrategy.Direct) {
            await MoveToDirectly(dest, tolerance);
            return Player.WithinRange(dest, tolerance);
        }

        if (!await TryNavmeshReady()) {
            if (throwOnFailure)
                Error($"Failed to build navmesh for zone #{IClientState.Get().TerritoryType}");
            return false;
        }

        await WaitWhile(() => Svc.Navmesh.PathfindInProgress, "WaitingForInProgressCalls");

        // TODO: revist this
        //var fly = Player.InFlight || config.Movement.HasFlag(MovementOptions.Fly) && Control.CanFly;
        //var pathTask = Svc.Navmesh.PathfindWithTolerance(Player!.Position, dest, fly, config.Tolerance ?? 3f);
        //ErrorIf(pathTask is null, "Failed to pathfind");

        //var waypoints = await pathTask!;
        //ErrorIf(waypoints is not { Count: > 0 }, "Failed to produce a path"); // TODO: teleport to nearest aetheryte on failure or something
        //ErrorIf(!Svc.Navmesh.MoveTo(waypoints!, fly), "Failed to MoveTo");

        if (!Svc.Navmesh.PathfindAndMoveCloseTo(dest, Player.InFlight || config.Movement.HasFlag(MovementOptions.Fly) && Control.CanFly, config.Tolerance ?? 3f)) {
            if (throwOnFailure)
                Error($"Failed to start pathfinding to destination [#{IClientState.Get().TerritoryType} - {dest}]");
            return false;
        }

        Status = $"Moving to {dest}";
        using var stop = new OnDispose(Svc.Navmesh.Stop);
        await NextFrame(); // tick so that vnav has a chance to flip to IsRunning

        if (stopCondition is null) {
            await WaitWhile(() => !Player.WithinRange(dest, tolerance) && (Svc.Navmesh.PathfindingInProgress || Svc.Navmesh.IsRunning()), "Navigate");
        }
        else {
            await WaitWhile(() => !Player.WithinRange(dest, tolerance) && !stopCondition() && (Svc.Navmesh.PathfindingInProgress || Svc.Navmesh.IsRunning()), "Navigate");
            if (stopCondition()) {
                await StopPathfinding();
                if (onStopReached is not null)
                    await onStopReached();
            }
        }

        if (config.Movement.HasFlag(MovementOptions.Dismount) && Player.WithinRange(dest, tolerance)) // only dismount if we're close
            await Dismount();
        return true;
    }

    public async Task MoveToDirectly(Vector3 dest, Func<bool> stopCondition) {
        using var scope = BeginScope("MoveDirectly");
        if (stopCondition())
            return;

        Status = $"Moving to {dest}";
        movement.DesiredPosition = dest;
        movement.Enabled = true;
        using var stop = new OnDispose(() => movement.Enabled = false);
        await WaitUntil(stopCondition, "WaitForCondition");
    }

    public async Task MoveToDirectly(Vector3 dest, float tolerance) {
        using var scope = BeginScope("MoveDirectlyWithTolerance");
        await MoveToDirectly(dest, () => Player.WithinRange(dest, tolerance));
    }

    public async Task TeleportTo(uint territoryId, FlagMapMarker flag, bool allowSameZoneTeleport = false)
        => await TeleportTo(territoryId, new Vector3(flag.XFloat, 0, flag.YFloat), allowSameZoneTeleport);

    public async Task TeleportTo(uint territoryId, Vector3 destination, bool allowSameZoneTeleport = false) {
        using var scope = BeginScope("Teleport");
        if (!allowSameZoneTeleport && IClientState.Get().TerritoryType == territoryId)
            return; // already in correct zone

        await StopPathfinding();

        // must wait for ui or else a world travel (that fades ui) will conflict because teleport is called before it fades back in
        await WaitWhile(() => Player.IsUiFading, "WaitForUiUnfade");

        // TODO: I need to generic system for all these firmament et al special cases
        var teleportTerritoryId = territoryId;
        var teleportDestination = destination;
        if (territoryId == 886) {
            teleportTerritoryId = 418;
            teleportDestination = Coords.AetherytePosition(70);
        }

        var closestAetheryteId = Coords.FindClosestAetheryte(teleportTerritoryId, teleportDestination, includeAethernet: true) ?? 0;
        var teleportAetheryteId = Coords.FindPrimaryAetheryte(closestAetheryteId);
        ErrorIf(teleportAetheryteId == 0, $"Failed to find aetheryte in [{territoryId}] {Sheets.TerritoryType.GetRowRef(territoryId).Value.PlaceName.Value.Name}");
        if (Sheets.Aetheryte.GetRowRef(teleportAetheryteId) is { Value.Territory.RowId: var destinationId, Value.PlaceName.Value.Name: var destinationName } &&
            (IClientState.Get().TerritoryType != destinationId || allowSameZoneTeleport)) {
            Status = $"Teleporting to {destinationName}";

            while (true) { // infinite loops are my passion
                await StopPathfinding();
                await WaitWhile(() => Player.IsBusy, "WaitForTeleportReady");

                // A previous task's teleport may have completed while we were waiting.
                if (!allowSameZoneTeleport && IClientState.Get().TerritoryType == destinationId)
                    break;

                var sawCast = false;
                var sawUiFade = false;
                ErrorIf(!ActionManager.Teleport(teleportAetheryteId), $"Failed to teleport to {teleportAetheryteId}");

                var castDeadline = Environment.TickCount64 + 3000;
                while (true) {
                    var isUiFading = Player.IsUiFading;
                    var isCasting = Player?.IsCasting ?? false;

                    if (isCasting)
                        sawCast = true;
                    if (isUiFading)
                        sawUiFade = true;

                    if (sawUiFade && !isUiFading) {
                        await WaitUntil(() => GameMain.IsTerritoryLoaded && Player.Interactable, "WaitTransportFinish");
                        break;
                    }

                    // cast ended, ui didn't fade, and cast didn't complete
                    // id resets after cast but elapsed doesn't until a new cast occurs. I'm assuming that it cannot be 5 and the teleport still gets cancelled
                    if (sawCast && !isCasting && !sawUiFade && ActionManager.GetCastAction() is not { Elapsed: 5 })
                        break;

                    // I think teleport can somehow return true without the cast going off, so this is (yet another) hack to just retry in that event
                    if (!sawCast && !sawUiFade && Environment.TickCount64 > castDeadline) {
                        Warning("Teleport cast never started, retrying");
                        break;
                    }

                    await NextFrame();
                }

                if (sawUiFade)
                    break;
            }
        }

        // still gotta use aethernet if target has a layover
        if (IClientState.Get().TerritoryType != territoryId)
            await UseAethernet(territoryId, destination);

        ErrorIf(IClientState.Get().TerritoryType != territoryId, $"Failed to reach territory (exp: {territoryId}, act: {IClientState.Get().TerritoryType})");
    }

    public async Task UseAethernet(uint territoryId, Vector3 destination) {
        using var scope = BeginScope("UseAethernet");
        if (territoryId == 886) {
            // firmament special case
            Status = $"Interacting with aetheryte to get to the Firmament";
            var (firmamentObjId, firmamentObjPos) = Coords.FindAetheryte(70);
            if (firmamentObjId is 0)
                return;
            if (!Player.WithinRange(firmamentObjPos, InteractRange.Aetheryte.MaxDistance))
                await MoveTo(firmamentObjPos, MovementConfig.Default.WithTolerance(InteractRange.Aetheryte), allowTeleportIfFaster: false, allowAethernet: false);
            if (Player.Mounted)
                await Dismount();
            await InteractUntil(firmamentObjId, () => AtkUnitBase.IsAddonReady("SelectString"), "WaitSelectFirmament", UiSkipOptions.Talk);
            PacketDispatcher.TeleportToFirmament(70);
            await WaitUntilTerritory(territoryId);
            return;
        }

        var sourceAetheryteId = Coords.FindClosestAetheryte(IClientState.Get().TerritoryType, Player!.Position, includeAethernet: true) ?? 0;
        var destinationAetheryteId = Coords.FindClosestAetheryte(territoryId, destination, includeAethernet: true) ?? 0;
        if (sourceAetheryteId == 0 || destinationAetheryteId == 0 || sourceAetheryteId == destinationAetheryteId)
            return;

        var sourcePrimary = Coords.FindPrimaryAetheryte(sourceAetheryteId);
        var destinationPrimary = Coords.FindPrimaryAetheryte(destinationAetheryteId);
        if (sourcePrimary == 0 || sourcePrimary != destinationPrimary)
            return;

        var (aetheryteId, aetherytePos) = Coords.FindAetheryte(sourceAetheryteId) is var sourceObj && sourceObj.id != 0 ? sourceObj : Coords.FindAetheryte(sourcePrimary);
        if (aetheryteId == 0)
            return;

        Status = $"Interacting with aethernet to get to [{territoryId}]";
        if (!Player.WithinRange(aetherytePos, InteractRange.Aetheryte.MaxDistance))
            await MoveTo(aetherytePos, MovementConfig.Default.WithTolerance(InteractRange.Aetheryte), allowTeleportIfFaster: false, allowAethernet: false);
        if (Player.Mounted)
            await Dismount();
        if (Sheets.Aetheryte.GetRow(sourceAetheryteId).IsAetheryte)
            await InteractUntil(aetheryteId, () => AtkUnitBase.IsAddonReady("SelectString"), "WaitSelectAethernet", UiSkipOptions.Talk);
        else
            await InteractUntil(aetheryteId, () => AtkUnitBase.IsAddonReady("TelepotTown"), "WaitForAddon");
        PacketDispatcher.TeleportToAethernet(sourceAetheryteId, destinationAetheryteId);
        await WaitUntilThenFalse(() => ICondition.Get()[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas], "TeleportStart");

        if (IClientState.Get().TerritoryType != territoryId)
            await WaitUntil(() => IClientState.Get().TerritoryType == territoryId && GameMain.IsTerritoryLoaded && Player.Interactable, "TeleportFinish");
        else
            await WaitUntil(() => GameMain.IsTerritoryLoaded && Player.Interactable, "TeleportFinishSameTerritory");
    }

    public async Task Mount() {
        using var scope = BeginScope(nameof(Mount));
        if (!Player.CanMount) return; // early return if not in mounting territories

        Status = "Mounting";
        while (!Player.Mounted) {
            if (!Player.IsBusy && !ActionManager.IsActionInUse(ActionType.GeneralAction, 24))
                ActionManager.UseAction(ActionType.GeneralAction, 24);
            await NextFrame();
        }
    }

    public async Task Dismount() {
        using var scope = BeginScope("Dismount");
        if (Player is null || !Player.Mounted) return;

        if (Player.InFlight) {
            if (Svc.Navmesh.NearestPointReachable(Player.Position) is { } nearestPoint)
                await MoveTo(nearestPoint, MovementConfig.Everything);
            else
                Warning($"No nearest landable point found from {Player.Position}. Dismounting may fail");
        }

        Status = "Dismounting";
        while (Player.Mounted) {
            // assuming from here on out that you cannot possibly be above ground that is unlandable
            if (Player.InFlight && !Player.IsAirDismountable) {
                Log($"Descending");
                ActionManager.UseAction(ActionType.GeneralAction, 23); // TODO: find a force ground function
                // await WaitWhile(() => Player.InFlight || !Player.IsAirDismountable, "WaitForGround");
            }
            else if (Player.InFlight && Player.IsAirDismountable) {
                Log($"Air Dismount");
                GameMain.ExecuteLocationCommand(LocationCommandFlag.Dismount, Player.Position, (int)Player.PackedRotation);
                //await WaitWhile(() => Player.Mounted, "WaitForDismount");
            }
            else if (Player.Mounted && !Player.InFlight) {
                Log($"Ground Dismount");
                GameMain.ExecuteCommand(CommandFlag.Dismount, 1);
                //await WaitWhile(() => Player.Mounted, "WaitForDismount");
            }
            await NextFrame();
        }
    }

    public async Task WaitUntilSkipping(Func<bool> condition, string scopeName, UiSkipOptions skip, int? selectStringIndex = null) {
        using var scope = BeginScope(scopeName);
        while (!condition()) {
            if (selectStringIndex is { } index && AtkUnitBase.IsAddonReady("SelectString")) {
                Log("selecting string...");
                AddonSelectString.Select(index);
            }
            if (skip.HasFlag(UiSkipOptions.Talk) && AtkUnitBase.IsAddonReady("Talk")) {
                Log("progressing talk...");
                AddonTalk.Progress();
            }
            if (skip.HasFlag(UiSkipOptions.YesNo) && AtkUnitBase.IsAddonReady("SelectYesno")) {
                Log("progressing yes/no...");
                AddonSelectYesno.Yes();
            }
            if (skip.HasFlag(UiSkipOptions.Request) && AtkUnitBase.IsAddonReady("Request")) {
                Log("progressing request...");
                AgentNpcTrade.TurnInRequests();
            }
            Log("waiting...");
            await NextFrame();
        }
    }

    public async Task InteractUntil(ulong instanceId, Func<bool> condition, string scopeName, UiSkipOptions skip = UiSkipOptions.None, int attempts = 3) {
        using var scope = BeginScope(scopeName);
        for (var attempt = 1; ; attempt++) {
            await WaitUntil(() => Player.CanInteract && !Player.IsMoving, "WaitForInteractReady");
            ErrorIf(!TargetSystem.InteractWith(instanceId), $"Failed to find object {instanceId:X} to interact with");

            var deadline = DateTime.Now.AddSeconds(5);
            await WaitUntilSkipping(() => condition() || DateTime.Now > deadline && !ICondition.Get()[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInEvent], "WaitForInteractResult", skip);
            if (condition())
                return;
            ErrorIf(attempt >= attempts, $"Interact with object {instanceId:X} was not accepted");
            Warning($"Interact with object {instanceId:X} was not accepted, retrying ({attempt}/{attempts})");
            await DelayMs(500);
        }
    }

    public async Task OpenShop(ulong vendorInstanceId, uint shopId, int attempts = 3) {
        using var scope = BeginScope(nameof(OpenShop));
        if (AgentShop.IsShopOpen(shopId))
            return;
        for (var attempt = 1; ; attempt++) {
            await WaitUntil(() => Player.CanInteract && !Player.IsMoving, "WaitForInteractReady");
            ErrorIf(!AgentShop.OpenShop(vendorInstanceId, shopId), $"Failed to open shop {shopId:X}");

            var deadline = DateTime.Now.AddSeconds(5);
            await WaitUntilSkipping(() => AgentShop.IsShopOpen(shopId) || DateTime.Now > deadline && !ICondition.Get()[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInEvent], "WaitShopOpen", UiSkipOptions.Talk);
            if (AgentShop.IsShopOpen(shopId))
                return;
            ErrorIf(attempt >= attempts, $"Shop {shopId:X} didn't open");
            Warning($"Shop {shopId:X} didn't open, retrying ({attempt}/{attempts})");
            await DelayMs(500);
        }
    }

    public async Task WaitUntilTerritory(uint territoryId) {
        using var scope = BeginScope("WaitUntilTerritory");
        var t = $"[#{territoryId}] {Sheets.TerritoryType.GetRowRef(territoryId).Value.PlaceName.Value.Name}";
        Status = t;
        Log($"waiting for territory {t}...");
        await WaitUntil(() => IClientState.Get().TerritoryType == territoryId && GameMain.IsTerritoryLoaded && Player.Interactable, "WaitingForTerritory");
    }

    public async Task DisbandParty() {
        using var scope = BeginScope(nameof(DisbandParty));
        if (AgentLookingForGroup.IsRecruiting) {
            Status = "Ending recruitment";
            AgentLookingForGroup.EndRecruitment();
            await WaitWhile(() => AgentLookingForGroup.IsRecruiting, "WaitForRecruitmentEnd", timeout: TimeSpan.FromSeconds(5), abortOnTimeout: false);
        }

        if (InfoProxyCrossRealm.IsLocalPlayerInParty() && (Player?.IsDead ?? false))
            await ReturnToHomepoint();

        // I yearn for a less jank way but square sucks
        var rejected = false;
        void OnLogMessage(ILogMessage msg) => rejected |= msg.LogMessageId is 324 or 325;
        IChatGui.Get().LogMessage += OnLogMessage;
        using var unsubscribe = new OnDispose(() => IChatGui.Get().LogMessage -= OnLogMessage);

        while (InfoProxyCrossRealm.IsLocalPlayerInParty()) {
            rejected = false;
            if (InfoProxyCrossRealm.IsLocalPlayerPartyLeader()) {
                Status = "Disbanding party";
                IPartyList.Get().DisbandParty(); // the ret value on this is pointless and just means the request was sent, not that it succeeded.
            }
            else {
                Status = "Leaving party";
                IPartyList.Get().LeaveParty();
            }
            await WaitWhile(() => InfoProxyCrossRealm.IsLocalPlayerInParty() && !rejected, "WaitForPartyGone", timeout: TimeSpan.FromSeconds(2), abortOnTimeout: false);
            if (rejected)
                await DelayMs(200);
        }
    }

    public async Task ReturnToHomepoint() {
        using var scope = BeginScope(nameof(ReturnToHomepoint));
        Status = "Returning to home point";
        await WaitUntil(() => Player.IsRevivable, "WaitForRevivable");
        GameMain.ExecuteCommand(CommandFlag.Revive.Value, AgentReviveOp.Return.Value);
        await WaitWhile(() => ICondition.Get()[Dalamud.Game.ClientState.Conditions.ConditionFlag.Unconscious], "WaitForAlive");
        await WaitUntil(() => GameMain.IsTerritoryLoaded && Player.Interactable, "WaitForInteractable");
    }

    public async Task WaitWhileBusy() {
        using var scope = BeginScope("WaitWhileBusy");
        await WaitWhile(() => Player.IsBusy, "WaitingForNotBusy");
    }

    public async Task InteractWith(IGameObject obj, Func<bool>? waitUntil = null, int? selectStringIndex = null, UiSkipOptions skip = UiSkipOptions.None) {
        using var scope = BeginScope("InteractWith");

        ErrorIf(waitUntil is null && (selectStringIndex != null || skip != UiSkipOptions.None), "Skip arguments provided but no wait condition");

        if (!obj.IsInInteractRange()) {
            Log("Not in interact range, moving closer");
            await MoveToDirectly(obj.Position, obj.IsInInteractRange);
        }

        Status = $"Interacting with {obj.GameObjectId}";
        await WaitWhile(() => Player.IsJumping, "WaitForAbleToInteract");
        const int maxAttempts = 5;
        for (var attempt = 0; attempt < maxAttempts; attempt++) {
            if (TargetSystem.InteractWith(obj.GameObjectId)) {
                if (waitUntil is { } condition) {
                    await WaitUntilSkipping(condition, "WaitingForNpcInteractionToFinish", skip, selectStringIndex);
                    return;
                }
                return;
            }
            await NextFrame();
        }
        ErrorIf(true, $"Failed to interact with object after {maxAttempts} tries");
    }

    private async Task<bool> TryNavmeshReady() {
        using var scope = BeginScope("WaitingForNavmesh");
        Status = "Waiting for Navmesh";
        await WaitUntil(() => Svc.Navmesh.IsReady || Svc.Navmesh.BuildProgress >= 0, "WaitForBuildStart");
        if (Svc.Navmesh.BuildProgress >= 0)
            await WaitWhile(() => Svc.Navmesh.BuildProgress >= 0, "BuildMesh");
        return Svc.Navmesh.IsReady;
    }

    private async Task NavmeshReady() {
        if (!await TryNavmeshReady())
            Error("Failed to build navmesh for the zone");
    }

    private async Task StopPathfinding() {
        Svc.Navmesh.Stop();
        movement.Enabled = false;
        if (Svc.Navmesh.PathfindingInProgress) {
            await WaitWhile(() => Svc.Navmesh.PathfindingInProgress, "WaitForPathfindingStop");
            Svc.Navmesh.Stop();
        }
    }
}

using AzusSecretVault.Core;
using clib.Services;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace AzusSecretVault.FateToolkit;

/// <summary>
/// The frame-driven FATE automation of the Fate Tool Kit module. It is deliberately split
/// from the tracker: without vnavmesh it still tracks and selects FATEs, and it only moves the
/// player or activates a BossMod preset when those plugins are available.
/// </summary>
internal sealed unsafe class FateToolkitGrind : FateKitRunningState
{
    private readonly ModuleContext _context;
    private readonly FateToolkitSettings _settings;
    private readonly FateToolkitIpc _ipc;
    private readonly Func<uint, string> _nameLookup;

    private uint _movingToFateId;
    private long _nextInteractAt;
    private List<ZoneItemTarget> _zoneTargets = [];
    private long _nextZoneTargetRefresh;
    private uint _pendingObstacleFateId;
    private long _obstacleWaitStarted;
    private bool _generatedObstacleMap;
    private readonly HashSet<uint> _obstacleMapBlacklist = [];
    private string? _ownedBossModPreset;
    private string? _previousBossModPreset;
    private long _nextZoneSwap;
    private int _clibRunGeneration;
    private ulong _approachTargetId;

    private const float RangedEngageDistance = 15f;
    private const float MeleeEngageDistance = 5f;

    /// <summary>The game's "Mount" general action; only used when the game reports it as usable.</summary>
    private const uint MountGeneralAction = 9;

    /// <summary>The game's "Dismount" general action.</summary>
    private const uint DismountGeneralAction = 23;

    private long _nextMountAt;
    private long _nextApproachAt;
    private bool _bossModAiTouched;
    private bool _bossModAiPrevious;

    public FateToolkitGrind(
        ModuleContext context,
        FateToolkitSettings settings,
        FateToolkitIpc ipc,
        Func<uint, string> nameLookup)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(ipc);
        ArgumentNullException.ThrowIfNull(nameLookup);

        _context = context;
        _settings = settings;
        _ipc = ipc;
        _nameLookup = nameLookup;
    }

    public bool Running { get; private set; }

    public bool PendingStopWhenSafe { get; set; }

    public int CompletedCount { get; private set; }

    public int? RunUntilCompleted { get; private set; }

    public int? RemainingUntilCompleted
        => RunUntilCompleted is { } runUntil ? Math.Max(0, runUntil - CompletedCount) : null;

    public string CurrentState { get; private set; } = "Idle";

    public bool CanSpendGemstones => _settings.SpendGemstones && GemstoneGrindMode.ShouldSpend;

    public IFateGrindMode GetCurrentMode() => FateGrindModes.GetByDisplayName(_settings.SelectedModeId);

    public void Toggle()
    {
        if (Running)
            Stop();
        else
            Start();
    }

    public void Start()
    {
        if (Running)
            return;

        Running = true;
        PendingStopWhenSafe = false;
        CompletedCount = 0;
        CurrentState = "Starting";
        EnableBossModAi();

        if (_settings.UseClibEngine)
        {
            // The bundled task engine always invokes the completion callback, even after a
            // stop. A generation guard keeps the callback of an old run from stopping a new one.
            var generation = ++_clibRunGeneration;
            Svc.Automation.Start(
                new FateClibTask(this, _settings, _ipc, _nameLookup),
                () => OnClibTaskCompleted(generation));
        }
    }

    private void OnClibTaskCompleted(int generation)
    {
        if (generation != _clibRunGeneration)
            return;

        Running = false;
        PendingStopWhenSafe = false;
        RunUntilCompleted = null;
        CurrentState = "Idle";
        ReleaseBossMod();
        RestoreBossModAi();
    }

    public void RunUntil(int count)
    {
        RunUntilCompleted = Math.Max(1, count);
        if (!Running)
            Start();
    }

    public void Stop()
    {
        _clibRunGeneration++;
        if (_settings.UseClibEngine)
            Svc.Automation.Stop();

        Running = false;
        PendingStopWhenSafe = false;
        RunUntilCompleted = null;
        CurrentState = "Idle";
        _movingToFateId = 0;
        _approachTargetId = 0;
        _zoneTargets = [];
        _pendingObstacleFateId = 0;
        _ipc.StopNavigation();
        if (_generatedObstacleMap)
        {
            _ipc.BossModClearTempMap();
            _generatedObstacleMap = false;
        }

        ReleaseBossMod();
        RestoreBossModAi();
    }

    public void OnFateReward()
    {
        if (!Running)
            return;

        CompletedCount++;
        if (RunUntilCompleted is { } runUntil && CompletedCount >= runUntil)
            PendingStopWhenSafe = true;
        else if (GetCurrentMode().IsComplete(this))
            PendingStopWhenSafe = true;
    }

    public void Update()
    {
        if (_settings.UseClibEngine)
        {
            if (Running && !Svc.Automation.Running)
            {
                Running = false;
                CurrentState = "Idle";
            }

            return;
        }

        if (!Running)
            return;

        var player = _context.ObjectTable.LocalPlayer;
        if (player is null)
        {
            CurrentState = "Waiting for player";
            return;
        }

        var manager = FateManager.Instance();
        var current = FateTracker.Current(manager, _nameLookup);
        if (current is { } engaged)
        {
            if (engaged.Progress < 100)
            {
                if (_movingToFateId != 0)
                {
                    _movingToFateId = 0;
                    _ipc.StopNavigation();
                }

                UpdateEngagement();
                EngageBossMod();
                CurrentState = "Engaging FATE";
                return;
            }

            CurrentState = "Waiting for FATE rewards";
            return;
        }

        ReleaseBossMod();

        if (PendingStopWhenSafe && !_context.Condition[ConditionFlag.InCombat])
        {
            Stop();
            return;
        }

        var hasTwist = FateTracker.HasTwistOfFate(player);
        RefreshZoneTargets();
        if (IsCurrentZoneTargetComplete() && !hasTwist && TrySwapZone())
            return;

        var eligible = FateTracker.Enumerate(manager, _nameLookup)
            .Where(fate => FateTracker.IsEligible(fate, _settings));
        var ordered = FateTracker.ApplySortOrder(eligible, _settings.SortOrder, player.Position, hasTwist).ToList();

        if (ordered.Count == 0)
        {
            HandleNoFates();
            return;
        }

        var next = ordered[0];
        if (TryStartObstacleMap(next) && !UpdateObstacleMap())
            return;

        if (_ipc.NavmeshAvailable && _ipc.NavReady())
        {
            if (_movingToFateId != next.Id || (!_ipc.NavIsRunning() && !_ipc.NavPathfindInProgress()))
            {
                _movingToFateId = next.Id;
                TryMount();
                // Allow flying whenever the zone and mount permit it; vnavmesh falls back
                // to a ground path on its own when flying is not possible.
                _ipc.PathfindAndMoveTo(next.Position, true);
            }

            CurrentState = $"Moving to FATE {next.Id}";
        }
        else
        {
            CurrentState = _ipc.NavmeshAvailable ? "Waiting for navmesh" : "vnavmesh not available";
        }

        TryActivateMotivationNpc(next, player.Position);
    }

    /// <summary>
    /// Mounts before long-distance movement so vnavmesh can fly. The game decides whether
    /// mounting is allowed (zone, duty, combat); if not, the ground path is used.
    /// </summary>
    private void TryMount()
    {
        if (_context.Condition[ConditionFlag.Mounted]
            || _context.Condition[ConditionFlag.InCombat]
            || _context.Condition[ConditionFlag.BetweenAreas]
            || Environment.TickCount64 < _nextMountAt)
        {
            return;
        }

        _nextMountAt = Environment.TickCount64 + 3000;
        var actionManager = ActionManager.Instance();
        if (actionManager == null
            || actionManager->GetActionStatus(ActionType.GeneralAction, MountGeneralAction) != 0)
        {
            return;
        }

        actionManager->UseAction(
            ActionType.GeneralAction,
            MountGeneralAction,
            0,
            0,
            ActionManager.UseActionMode.None,
            0,
            null);
    }

    /// <summary>Leaves the mount once the enemy is in range, so actions can be used.</summary>
    private void TryDismount()
    {
        if (!_context.Condition[ConditionFlag.Mounted])
            return;

        var actionManager = ActionManager.Instance();
        if (actionManager == null
            || actionManager->GetActionStatus(ActionType.GeneralAction, DismountGeneralAction) != 0)
        {
            return;
        }

        actionManager->UseAction(
            ActionType.GeneralAction,
            DismountGeneralAction,
            0,
            0,
            ActionManager.UseActionMode.None,
            0,
            null);
    }

    /// <summary>
    /// Melee jobs (tanks and melee DPS) close in to weapon range; everything else keeps a
    /// ranged distance so casters are not dragged into the enemy.
    /// </summary>
    private static float EngageDistanceFor(uint jobId) => IsMeleeJob(jobId)
        ? MeleeEngageDistance
        : RangedEngageDistance;

    private static bool IsMeleeJob(uint jobId) => jobId is
        1 or 2 or 3 or 4
        or 19 or 20 or 21 or 22
        or 30 or 32 or 34 or 37 or 39 or 40;

    private void TryActivateMotivationNpc(FateSnapshot fate, Vector3 playerPosition)
    {
        var manager = FateManager.Instance();
        if (manager is null || manager->CurrentFate is not null)
            return;

        var motivationNpcId = manager->GetFateById((ushort)fate.Id) is var context && context is not null
            ? context->MotivationNpc
            : 0;
        if (motivationNpcId == 0 || motivationNpcId == 0xE0000000)
            return;

        var npc = _context.ObjectTable.FirstOrDefault(obj => obj.EntityId == motivationNpcId);
        if (npc is null)
            return;

        if (Vector3.Distance(playerPosition, npc.Position) > 5f)
            return;

        if (Environment.TickCount64 < _nextInteractAt)
            return;

        _nextInteractAt = Environment.TickCount64 + 1000;
        TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.Address);
    }

    private void HandleNoFates()
    {
        if (PendingStopWhenSafe)
        {
            Stop();
            return;
        }

        if (TrySwapZone())
            return;

        CurrentState = "Waiting for FATEs";
    }

    private bool TrySwapZone()
    {
        // A grind mode that supplies its own zones may swap even when the manual option is off.
        var hasModeZones = GetCurrentMode().GetAllowedZones() is { Count: > 0 };
        if ((!hasModeZones && !_settings.SwapZones)
            || !_ipc.LifestreamAvailable
            || _ipc.LifestreamBusy()
            || _context.Condition[ConditionFlag.InCombat]
            || _context.Condition[ConditionFlag.BoundByDuty]
            || Environment.TickCount64 < _nextZoneSwap)
        {
            return false;
        }

        if (GetSwapZone() is not { } zone || zone == _context.TerritoryType)
            return false;

        _nextZoneSwap = Environment.TickCount64 + 30_000;
        var zoneName = _context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()
            .TryGetRow(zone, out var territory) && territory.PlaceName.Value.Name.ToString() is { Length: > 0 } name
            ? name
            : zone.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!_ipc.LifestreamExecute($"tp {zoneName}"))
            return false;

        CurrentState = "Swapping zones";
        return true;
    }

    private void RefreshZoneTargets()
    {
        var now = Environment.TickCount64;
        if (now < _nextZoneTargetRefresh)
            return;

        _nextZoneTargetRefresh = now + 1000;
        var targets = GetCurrentMode().GetZoneItemTargets(this);
        _zoneTargets = targets?.ToList() ?? [];
        for (var i = 0; i < _zoneTargets.Count; i++)
        {
            var target = _zoneTargets[i];
            target.IsComplete = GetItemCount(target.ItemId) >= target.RequiredCount;
            _zoneTargets[i] = target;
        }
    }

    private bool IsCurrentZoneTargetComplete()
        => _zoneTargets.Count > 0
        && !_zoneTargets.Any(target => target.TerritoryId == _context.TerritoryType && !target.IsComplete);

    private static int GetItemCount(uint itemId)
    {
        var manager = InventoryManager.Instance();
        return manager is null ? 0 : manager->GetInventoryItemCount(itemId);
    }

    internal bool TryStartObstacleMap(FateSnapshot fate)
    {
        if (_pendingObstacleFateId != 0)
            return true;
        if (!_ipc.BossModAvailable || _ipc.BossModHasTempMap() || _obstacleMapBlacklist.Contains(fate.Id))
            return false;

        if (!_ipc.BossModGenerateObstacleMap(fate.Position, fate.Radius + 10f))
        {
            _obstacleMapBlacklist.Add(fate.Id);
            return false;
        }

        _pendingObstacleFateId = fate.Id;
        _obstacleWaitStarted = Environment.TickCount64;
        _generatedObstacleMap = true;
        return true;
    }

    internal bool UpdateObstacleMap()
    {
        if (_pendingObstacleFateId == 0)
            return true;

        var status = _ipc.BossModGenerationStatus();
        if (status == TaskStatus.RanToCompletion)
        {
            _pendingObstacleFateId = 0;
            return true;
        }

        if (status != TaskStatus.Faulted
            && Environment.TickCount64 - _obstacleWaitStarted <= 15_000)
        {
            CurrentState = "Generating obstacle map";
            return false;
        }

        _obstacleMapBlacklist.Add(_pendingObstacleFateId);
        _ipc.BossModClearTempMap();
        _generatedObstacleMap = false;
        _pendingObstacleFateId = 0;
        return true;
    }

    internal uint? GetSwapZone()
    {
        if (_zoneTargets.Count > 0)
        {
            var incomplete = _zoneTargets
                .Where(target => !target.IsComplete)
                .Select(target => target.TerritoryId)
                .Distinct()
                .ToList();
            if (incomplete.Count > 0)
            {
                var other = incomplete.FirstOrDefault(id => id != _context.TerritoryType);
                return other != 0 ? other : incomplete[0];
            }
        }

        var allowed = GetCurrentMode().GetAllowedZones();
        if (allowed is { Count: > 0 })
        {
            // Never return 0 (no match): callers would teleport to territory 0.
            var other = allowed.FirstOrDefault(id => id != _context.TerritoryType);
            return other != 0 ? other : null;
        }

        var player = _context.ObjectTable.LocalPlayer;
        if (player is null)
            return null;

        var levels = BuildZoneFateLevels();
        var currentExpansion = _context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()
            .TryGetRow(_context.TerritoryType, out var current)
            ? current.ExVersion.RowId
            : 0;

        var candidates = new List<uint>();
        var sameExpansion = new List<uint>();
        var sheet = _context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>();
        foreach (var row in sheet)
        {
            if (!row.IsInUse || row.IsPvpZone || row.RowId == _context.TerritoryType)
                continue;
            if (row.TerritoryIntendedUse.RowId is not 1)
                continue;
            if (!levels.TryGetValue(row.RowId, out var range)
                || range.Max < _settings.MinLevel
                || range.Min > _settings.MaxLevel)
            {
                continue;
            }

            candidates.Add(row.RowId);
            if (row.ExVersion.RowId == currentExpansion)
                sameExpansion.Add(row.RowId);
        }

        var pool = sameExpansion.Count > 0 ? sameExpansion : candidates;
        if (pool.Count == 0)
            return null;

        // Rotate through the candidates instead of using a random generator.
        return pool[(int)((ulong)Environment.TickCount64 % (ulong)pool.Count)];
    }

    /// <summary>Lowest and highest FATE level per territory, taken from the Fate sheet.</summary>
    private Dictionary<uint, (byte Min, byte Max)> BuildZoneFateLevels()
    {
        var result = new Dictionary<uint, (byte Min, byte Max)>();
        var fates = _context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Fate>();
        var levels = _context.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Level>();

        foreach (var fate in fates)
        {
            if (fate.ClassJobLevel == 0)
                continue;
            if (!levels.TryGetRow(fate.Location, out var level))
                continue;

            var territoryId = level.Territory.RowId;
            if (territoryId == 0)
                continue;

            var fateLevel = fate.ClassJobLevel;
            result[territoryId] = result.TryGetValue(territoryId, out var range)
                ? (Math.Min(range.Min, fateLevel), Math.Max(range.Max, fateLevel))
                : (fateLevel, fateLevel);
        }

        return result;
    }

    internal void SetState(string state) => CurrentState = state;
    internal void StopFromTask() => Stop();

    /// <summary>
    /// Targets the nearest FATE enemy and walks closer while it is out of a comfortable
    /// range. The actual attacking is left to the player's combat plugin.
    /// </summary>
    internal void UpdateEngagement()
    {
        FateEnemyTargeter.Update(_context);

        var player = _context.ObjectTable.LocalPlayer;
        var target = _context.TargetManager.Target;
        if (player is null || target is null)
            return;

        if (Vector3.Distance(target.Position, player.Position) <= EngageDistanceFor(player.ClassJob.RowId))
        {
            if (_approachTargetId != 0)
            {
                _ipc.StopNavigation();
                _approachTargetId = 0;
            }

            // Mounted players cannot attack; the game allows the dismount action here.
            TryDismount();
            return;
        }

        if (!_ipc.NavmeshAvailable || !_ipc.NavReady())
            return;

        if (Environment.TickCount64 < _nextApproachAt)
            return;

        if (_approachTargetId == target.EntityId
            && (_ipc.NavIsRunning() || _ipc.NavPathfindInProgress()))
        {
            return;
        }

        _nextApproachAt = Environment.TickCount64 + 500;
        _approachTargetId = target.EntityId;
        // In combat the game does not allow flying, so a flying path would never start.
        _ipc.PathfindAndMoveTo(target.Position, !_context.Condition[ConditionFlag.InCombat]);
    }

    /// <summary>
    /// Turns BossMod's AI on for the run and remembers the previous state, so stopping the
    /// automation puts it back the way the player had it.
    /// </summary>
    private void EnableBossModAi()
    {
        if (!_settings.EnableBossModAi)
            return;

        _bossModAiPrevious = _ipc.BossModAiEnabled();
        if (_bossModAiPrevious)
            return;

        if (_ipc.SetBossModAi(true))
            _bossModAiTouched = true;
    }

    private void RestoreBossModAi()
    {
        if (!_bossModAiTouched)
            return;

        _bossModAiTouched = false;
        _ipc.SetBossModAi(_bossModAiPrevious);
    }

    internal void EngageBossMod()
    {
        if (!_ipc.BossModAvailable || string.IsNullOrWhiteSpace(_settings.BossModPreset))
            return;

        var preset = _settings.BossModPreset;
        if (string.Equals(_ownedBossModPreset, preset, StringComparison.Ordinal)
            && string.Equals(_ipc.BossModActivePreset(), preset, StringComparison.Ordinal))
        {
            return;
        }

        _previousBossModPreset ??= _ipc.BossModActivePreset();
        if (_ipc.BossModSetActive(preset))
            _ownedBossModPreset = preset;
    }

    internal void ReleaseBossMod()
    {
        if (_ownedBossModPreset is null)
            return;

        if (string.IsNullOrEmpty(_previousBossModPreset))
            _ipc.BossModClearActive();
        else
            _ipc.BossModSetActive(_previousBossModPreset);

        _ownedBossModPreset = null;
        _previousBossModPreset = null;
    }

    public void OnTerritoryChanged()
    {
        _movingToFateId = 0;
        _approachTargetId = 0;
        _ipc.StopNavigation();
    }

    public void Dispose() => Stop();
}

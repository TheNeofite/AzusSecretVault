using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

namespace AzusSecretVault.NoClippy;

/// <summary>
/// Animation-lock compensation and encounter statistics from NoClippy, driven by the hooks of
/// <see cref="NoClippyGame"/>. Instance-owned port of the upstream modules.
/// </summary>
internal sealed unsafe class NoClippyAutomation : IDisposable
{
    private const float SimulatedRtt = 0.04f;

    private readonly ModuleContext _context;
    private readonly NoClippySettings _settings;
    private readonly NoClippyGame _game;
    private readonly Action _saveSettings;
    private readonly int[] _intervalPackets = new int[5];
    private readonly Dictionary<ushort, float> _appliedAnimationLocks = new();
    private float _delay = -1;
    private int _packetsSent;
    private bool _isCasting;
    private float _intervalPacketsTimer;
    private int _intervalPacketsIndex;
    private bool _enableAnticheat;
    private bool _saveConfig;
    private bool _enabled;
    private bool _disposed;

    private DateTime _begunEncounter = DateTime.MinValue;
    private ushort _lastDetectedClip;
    private float _currentWastedGcd;
    private float _encounterTotalClip;
    private float _encounterTotalWaste;

    public NoClippyAutomation(
        ModuleContext context,
        NoClippySettings settings,
        NoClippyGame game,
        Action saveSettings)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(saveSettings);

        _context = context;
        _settings = settings;
        _game = game;
        _saveSettings = saveSettings;
    }

    public bool IsDryRunEnabled => _enableAnticheat || _settings.EnableDryRun;

    /// <summary>Clears the "another lock modifier detected" latch, like the original's checkbox.</summary>
    public void ResetAnticheatLatch() => _enableAnticheat = false;

    public void Enable()
    {
        if (_enabled || _disposed)
            return;

        _enabled = true;
        _game.OnUseActionLocation += UseActionLocation;
        _game.OnCastBegin += CastBegin;
        _game.OnCastInterrupt += CastInterrupt;
        _game.OnReceiveActionEffect += ReceiveActionEffect;
        _game.OnUpdate += Update;
        _game.OnNetworkMessage += NetworkMessage;
    }

    public void Disable()
    {
        if (!_enabled)
            return;

        _enabled = false;
        _game.OnUseActionLocation -= UseActionLocation;
        _game.OnCastBegin -= CastBegin;
        _game.OnCastInterrupt -= CastInterrupt;
        _game.OnReceiveActionEffect -= ReceiveActionEffect;
        _game.OnUpdate -= Update;
        _game.OnNetworkMessage -= NetworkMessage;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Disable();
    }

    private float AverageDelay(float currentDelay, float weight) =>
        _delay > 0
            ? _delay = _delay * (1 - weight) + currentDelay * weight
            : _delay = currentDelay;

    private float GetAnimationLock(uint actionId)
    {
        var baseLock = _settings.AnimationLocks.TryGetValue(actionId, out var animationLock)
            && animationLock >= 0.5f
                ? animationLock
                : NoClippyGame.DefaultClientAnimationLock;
        return baseLock + SimulatedRtt;
    }

    private void UpdateDatabase(uint actionId, float animationLock)
    {
        if (_settings.AnimationLocks.TryGetValue(actionId, out var oldLock) && oldLock == animationLock)
            return;

        _settings.AnimationLocks[actionId] = animationLock;
        _saveConfig = true;
        _context.PluginLog.Debug($"NoClippy recorded {F2Ms(animationLock)} ms animation lock for {actionId}.");
    }

    private unsafe void UseActionLocation(
        nint actionManager,
        uint actionType,
        uint actionId,
        ulong targetedActorId,
        nint vectorLocation,
        uint param,
        byte ret)
    {
        if (!_settings.EnableAnimLockComp)
            return;

        _packetsSent = _intervalPackets.Sum();
        if (_game.ActionManager->AnimationLock != NoClippyGame.DefaultClientAnimationLock)
            return;

        var id = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.GetSpellIdForAction(
            (ActionType)actionType, actionId);
        var animationLock = GetAnimationLock(id);
        if (!IsDryRunEnabled)
        {
            _game.ActionManager->AnimationLock = animationLock;
            _appliedAnimationLocks[_game.ActionManager->CurrentSequence] = animationLock;
        }

        Log($"Applying {F2Ms(animationLock)} ms animation lock for {actionType} {actionId} ({id})");
    }

    private void CastBegin(uint entityId) => _isCasting = true;

    private void CastInterrupt(nint actionManager) => _isCasting = false;

    private unsafe void ReceiveActionEffect(
        uint casterEntityId,
        Character* casterPtr,
        Vector3* targetPos,
        ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects,
        GameObjectId* targetEntityIds,
        float oldLock,
        float newLock)
    {
        if (!_settings.EnableAnimLockComp)
            return;

        try
        {
            if (oldLock == newLock || (nint)casterPtr != _context.ObjectTable.LocalPlayer?.Address)
                return;

            // Ignore cast locks (caster tax, teleport, limit break).
            if (_isCasting)
            {
                _isCasting = false;
                newLock += oldLock;
                if (!IsDryRunEnabled)
                    _game.ActionManager->AnimationLock = newLock;

                Log($"Cast lock: {F2Ms(newLock)} ms (+{F2Ms(oldLock)})");
                return;
            }

            if (newLock != header->AnimationLock)
            {
                PrintError(
                    "Mismatched animation lock offset. Another plugin may be modifying the animation lock.");
                return;
            }

            // Special case to (mostly) prevent accidentally using XivAlexander at the same time.
            var isUsingAlexander = newLock % 0.01 is >= 0.0005f and <= 0.0095f;
            if (!_enableAnticheat && isUsingAlexander)
            {
                _enableAnticheat = true;
                PrintError(
                    $"Unexpected lock of {F2Ms(newLock)} ms. Dry run was temporarily enabled. " +
                    "Disable other plugins or programs that affect the animation lock.");
            }

            var sequence = header->SourceSequence; // 0 for some special actions
            var actionId = header->SpellId;
            var appliedLock = _appliedAnimationLocks.GetValueOrDefault(sequence, 0.5f);
            if (sequence == _game.ActionManager->CurrentSequence)
                _appliedAnimationLocks.Clear();

            var lastRecordedLock = IsDryRunEnabled ? newLock : appliedLock - SimulatedRtt;
            if (!_enableAnticheat)
                UpdateDatabase(actionId, newLock);

            var correction = newLock - lastRecordedLock;
            var rtt = appliedLock - oldLock;
            if (rtt <= SimulatedRtt)
            {
                Log($"RTT ({F2Ms(rtt)} ms) was lower than {F2Ms(SimulatedRtt)} ms; no adjustment.");
                return;
            }

            var previousAverage = _delay;
            var newAverage = AverageDelay(rtt, _packetsSent > 1 ? 0.1f : 1f);
            var average = Math.Max(previousAverage > 0 ? previousAverage : newAverage, 0.001f);
            var variationMultiplier = Math.Max(rtt / average, 1) - 1;
            var networkVariation = SimulatedRtt * variationMultiplier;
            var adjustedAnimationLock = Math.Max(oldLock + correction + networkVariation, 0);

            if (!IsDryRunEnabled && float.IsFinite(adjustedAnimationLock) && adjustedAnimationLock < 10)
            {
                _game.ActionManager->AnimationLock = adjustedAnimationLock;
                _settings.TotalAnimationLockReduction += newLock - adjustedAnimationLock;
                _settings.TotalActionsReduced++;
                if (!_saveConfig && _context.Condition[ConditionFlag.InCombat])
                    _saveConfig = true;
            }

            if (!_settings.EnableLogging)
                return;

            var builder = new StringBuilder(IsDryRunEnabled ? "[DRY] " : string.Empty)
                .Append(System.Globalization.CultureInfo.InvariantCulture, $"Action: {actionId} ")
                .Append(lastRecordedLock != newLock
                    ? $"({F2Ms(lastRecordedLock)} > {F2Ms(newLock)} ms)"
                    : $"({F2Ms(newLock)} ms)")
                .Append(System.Globalization.CultureInfo.InvariantCulture, $" || RTT: {F2Ms(rtt)} (+{variationMultiplier:P0}) ms");
            if (_enableAnticheat)
                builder.Append(System.Globalization.CultureInfo.InvariantCulture, $" [Alexander: {F2Ms(rtt - (appliedLock - SimulatedRtt - newLock))} ms]");
            if (!IsDryRunEnabled)
                builder.Append(System.Globalization.CultureInfo.InvariantCulture, $" || Lock: {F2Ms(oldLock)} > {F2Ms(adjustedAnimationLock)} ({F2Ms(correction + networkVariation):+0;-#}) ms");
            builder.Append(System.Globalization.CultureInfo.InvariantCulture, $" || Packets: {_packetsSent}");

            _context.PluginLog.Debug(builder.ToString());
        }
#pragma warning disable CA1031 // A failed adjustment must stay contained in the module.
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "NoClippy failed while adjusting the animation lock.");
        }
#pragma warning restore CA1031
    }

    private void NetworkMessage()
    {
        if (_settings.EnableAnimLockComp)
            _intervalPackets[_intervalPacketsIndex]++;
    }

    private void Update()
    {
        if (_saveConfig && _context.Condition[ConditionFlag.BetweenAreas])
        {
            _saveSettings();
            _saveConfig = false;
        }

        _intervalPacketsTimer += (float)_context.UpdateDelta.TotalSeconds;
        while (_intervalPacketsTimer >= 0.01f)
        {
            _intervalPacketsTimer -= 0.01f;
            _intervalPacketsIndex = (_intervalPacketsIndex + 1) % _intervalPackets.Length;
            _intervalPackets[_intervalPacketsIndex] = 0;
        }

        UpdateStats();
    }

    private void UpdateStats()
    {
        if (!_settings.EnableEncounterStats)
        {
            if (_begunEncounter != DateTime.MinValue)
                EndEncounter();
            return;
        }

        if (_context.Condition[ConditionFlag.InCombat])
        {
            if (_begunEncounter == DateTime.MinValue)
                BeginEncounter();

            DetectClipping();
            DetectWastedGcd();
        }
        else if (_begunEncounter != DateTime.MinValue)
        {
            EndEncounter();
        }
    }

    private void BeginEncounter()
    {
        _begunEncounter = DateTime.UtcNow;
        _encounterTotalClip = 0;
        _encounterTotalWaste = 0;
        _currentWastedGcd = 0;
    }

    private void EndEncounter()
    {
        var span = DateTime.UtcNow - _begunEncounter;
        var formattedTime = $"{Math.Floor(span.TotalMinutes):00}:{span.Seconds:00}";
        _context.PluginLog.Information(
            $"NoClippy [{formattedTime}] encounter stats: {_encounterTotalClip:0.00} s clipping, " +
            $"{_encounterTotalWaste:0.00} s wasted GCD.");
        _begunEncounter = DateTime.MinValue;
    }

    private unsafe void DetectClipping()
    {
        var animationLock = _game.ActionManager->AnimationLock;
        if (_lastDetectedClip == _game.ActionManager->CurrentSequence
            || _game.ActionManager->IsGcdRecastActive
            || animationLock <= 0)
        {
            return;
        }

        if (animationLock != 0.1f)
        {
            _encounterTotalClip += animationLock;
            if (_settings.EnableEncounterStatsLogging)
                _context.PluginLog.Debug($"NoClippy GCD clip: {F2Ms(animationLock)} ms");
        }

        _lastDetectedClip = _game.ActionManager->CurrentSequence;
    }

    private unsafe void DetectWastedGcd()
    {
        if (!_game.ActionManager->IsGcdRecastActive && !_game.ActionManager->IsQueued)
        {
            if (_game.ActionManager->AnimationLock > 0)
                return;

            _currentWastedGcd += ImGui.GetIO().DeltaTime;
        }
        else if (_currentWastedGcd > 0)
        {
            _encounterTotalWaste += _currentWastedGcd;
            if (_settings.EnableEncounterStatsLogging)
                _context.PluginLog.Debug($"NoClippy wasted GCD: {F2Ms(_currentWastedGcd)} ms");
            _currentWastedGcd = 0;
        }
    }

    private void Log(string message)
    {
        if (_settings.EnableLogging)
            _context.PluginLog.Debug(message);
    }

    private void PrintError(string message)
        => _context.ChatGui.PrintError($"[{Plugin.DisplayName}] {message}");

    private static int F2Ms(float value) => (int)Math.Round(value * 1000);
}

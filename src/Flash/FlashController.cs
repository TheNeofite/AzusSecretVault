using AzusSecretVault.Core;
using Dalamud.Game.ClientState.Objects.Types;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace AzusSecretVault.Flash;

/// <summary>
/// The detection and gear-state logic of Flash: schedules strips after a trigger, tracks
/// altered characters and restores their captured appearance afterwards.
/// </summary>
internal sealed class FlashController : IDisposable
{
    private readonly ModuleContext _context;
    private readonly FlashSettings _settings;
    private readonly FlashGlamourer _glamourer;
    private readonly FlashDebugLog _debugLog;
    private readonly FlashGameHooks _hooks;
    private readonly FlashEmoteWatcher _watcher;

    // Emotes waiting out their trigger delay before gear is changed.
    private readonly List<PendingStrip> _pendingStrips = [];

    // Characters currently wearing Flash-altered gear, mapped to the trigger type that
    // caused it. Emote triggers revert via animation-end polling; action triggers have no
    // animation state to poll and rely on their duration instead.
    private readonly Dictionary<ulong, FlashTriggerType> _alteredCharacters = [];

    // Scheduled forced reverts for entries with UseDuration.
    private readonly List<PendingForcedRevert> _pendingForcedReverts = [];

    // Full Glamourer state captured right before stripping, keyed by GameObjectId.
    private readonly Dictionary<ulong, string> _savedGlamourerStates = [];

    private bool _disposed;

    private readonly record struct PendingStrip(ulong GameObjectId, FlashEntry Entry, DateTime StripAt);

    private readonly record struct PendingForcedRevert(ulong GameObjectId, DateTime RevertAt);

    public FlashController(
        ModuleContext context,
        FlashSettings settings,
        FlashGlamourer glamourer,
        FlashDebugLog debugLog)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(glamourer);
        ArgumentNullException.ThrowIfNull(debugLog);

        _context = context;
        _settings = settings;
        _glamourer = glamourer;
        _debugLog = debugLog;

        _hooks = new FlashGameHooks(context.GameInteropProvider, context.PluginLog);
        _hooks.LocalPlayerEmoteExecuted += OnLocalPlayerEmoteExecuted;
        _hooks.LocalPlayerActionUsed += OnLocalPlayerActionUsed;

        _watcher = new FlashEmoteWatcher(context.ChatGui, context.PluginLog);
        _watcher.EmoteMessageSeen += OnEmoteMessageSeen;
    }

    /// <summary>True while the original Flash plugin owns the feature and this one ignores triggers.</summary>
    public bool Suspended { get; private set; }

    /// <summary>Runs the pending work. Call from a framework update.</summary>
    public void Update()
    {
        if (Suspended || _disposed)
            return;

        // Check animation-ended characters first, so a character stripped this very frame
        // is not immediately re-checked before the animation registered as playing.
        ProcessAlteredCharacters();
        ProcessForcedReverts();
        ProcessPendingStrips();
    }

    /// <summary>Pauses all handling and restores everything this module changed.</summary>
    public void Suspend()
    {
        if (Suspended)
            return;

        Suspended = true;
        RevertAll();
    }

    /// <summary>Resumes trigger handling after the original plugin was unloaded.</summary>
    public void Resume() => Suspended = false;

    /// <summary>Dumps the local player's decoded Glamourer state to the Dalamud log.</summary>
    public void DumpLocalPlayerState()
    {
        var localPlayer = _context.ObjectTable.LocalPlayer;
        if (localPlayer is null)
        {
            _context.ChatGui.Print("Flash: no local player found.");
            return;
        }

        var state = _glamourer.CaptureState(localPlayer);
        if (state is null)
        {
            _context.ChatGui.Print("Flash: capturing the Glamourer state failed - see the Dalamud log.");
            return;
        }

        var decoded = FlashGlamourer.DecodeStateForDiagnostics(state);
        _context.PluginLog.Information($"Flash: decoded Glamourer state:\n{decoded}");
        _context.ChatGui.Print("Flash: decoded state written to the Dalamud log.");
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _hooks.LocalPlayerEmoteExecuted -= OnLocalPlayerEmoteExecuted;
        _hooks.LocalPlayerActionUsed -= OnLocalPlayerActionUsed;
        _watcher.EmoteMessageSeen -= OnEmoteMessageSeen;
        _watcher.Dispose();
        _hooks.Dispose();
        RevertAll();
    }

    private void RevertAll()
    {
        foreach (var (gameObjectId, _) in new Dictionary<ulong, FlashTriggerType>(_alteredCharacters))
        {
            var character = FindCharacter(gameObjectId);
            if (character is not null)
                RevertCharacterGear(character, gameObjectId);
        }

        _alteredCharacters.Clear();
        _pendingStrips.Clear();
        _pendingForcedReverts.Clear();
        _savedGlamourerStates.Clear();
    }

    private void OnLocalPlayerEmoteExecuted(ushort emoteId)
    {
        var match = FindMatchById(emoteId);
        _debugLog.Add("Emote", emoteId, ResolveEmoteName(emoteId), match is not null);

        if (!_settings.PluginEnabled || Suspended)
            return;

        var localPlayer = _context.ObjectTable.LocalPlayer;
        if (localPlayer is null)
            return;

        HandleTriggerForCharacter(match, localPlayer);
    }

    private void OnLocalPlayerActionUsed(uint actionId)
    {
        var match = FindMatchByActionId(actionId);
        _debugLog.Add("Action", actionId, ResolveActionName(actionId), match is not null);

        if (!_settings.PluginEnabled || Suspended)
            return;

        var localPlayer = _context.ObjectTable.LocalPlayer;
        if (localPlayer is null)
            return;

        HandleTriggerForCharacter(match, localPlayer);
    }

    private void OnEmoteMessageSeen(string senderName, string messageText)
    {
        if (!_settings.PluginEnabled || Suspended)
            return;

        var localPlayer = _context.ObjectTable.LocalPlayer;

        // Self-performed emotes usually render without a separate sender name.
        var isLocalPlayer = string.IsNullOrEmpty(senderName)
            || (localPlayer is not null
                && string.Equals(senderName, localPlayer.Name.TextValue, StringComparison.Ordinal));
        if (isLocalPlayer)
            return;

        var target = FindCharacterByName(senderName);
        if (target is null)
            return;

        HandleTriggerForCharacter(FindMatchByText(messageText), target);
    }

    private void HandleTriggerForCharacter(FlashEntry? match, ICharacter target)
    {
        _pendingStrips.RemoveAll(p => p.GameObjectId == target.GameObjectId);

        if (match is not null)
        {
            _pendingForcedReverts.RemoveAll(p => p.GameObjectId == target.GameObjectId);
            _pendingStrips.Add(new PendingStrip(
                target.GameObjectId,
                match,
                DateTime.UtcNow.AddSeconds(match.TriggerDelaySeconds)));
            return;
        }

        // An unmatched emote immediately cancels an emote-triggered change. An action-
        // triggered one is left alone: the action hook fires for every action, so any
        // auto-attack would otherwise cancel the effect. Its duration handles the revert.
        if (_alteredCharacters.TryGetValue(target.GameObjectId, out var triggerType)
            && triggerType == FlashTriggerType.Emote)
        {
            _alteredCharacters.Remove(target.GameObjectId);
            _pendingForcedReverts.RemoveAll(p => p.GameObjectId == target.GameObjectId);
            RevertCharacterGear(target, target.GameObjectId);
        }
    }

    private void RevertCharacterGear(ICharacter character, ulong gameObjectId)
    {
        if (_savedGlamourerStates.Remove(gameObjectId, out var savedState))
        {
            if (_glamourer.RestoreGearFromState(character, savedState, _settings.EnabledSlots))
                return;

            if (_glamourer.RestoreState(character, savedState))
                return;
        }

        _glamourer.Revert(character);
    }

    private void ProcessAlteredCharacters()
    {
        if (_alteredCharacters.Count == 0)
            return;

        // Snapshot: the revert below can mutate the dictionary mid-iteration.
        foreach (var (gameObjectId, triggerType) in new Dictionary<ulong, FlashTriggerType>(_alteredCharacters))
        {
            if (triggerType != FlashTriggerType.Emote)
                continue;

            var character = FindCharacter(gameObjectId);
            if (character is null)
            {
                _alteredCharacters.Remove(gameObjectId);
                _pendingForcedReverts.RemoveAll(p => p.GameObjectId == gameObjectId);
                _savedGlamourerStates.Remove(gameObjectId);
                continue;
            }

            if (!FlashNative.IsEmoting(character.Address))
            {
                _alteredCharacters.Remove(gameObjectId);
                _pendingForcedReverts.RemoveAll(p => p.GameObjectId == gameObjectId);
                RevertCharacterGear(character, gameObjectId);
            }
        }
    }

    private void ProcessForcedReverts()
    {
        if (_pendingForcedReverts.Count == 0)
            return;

        var now = DateTime.UtcNow;
        for (var i = _pendingForcedReverts.Count - 1; i >= 0; i--)
        {
            var pending = _pendingForcedReverts[i];
            if (pending.RevertAt > now)
                continue;

            _pendingForcedReverts.RemoveAt(i);

            if (!_alteredCharacters.Remove(pending.GameObjectId))
                continue; // Already reverted naturally.

            var character = FindCharacter(pending.GameObjectId);
            if (character is not null)
                RevertCharacterGear(character, pending.GameObjectId);
            else
                _savedGlamourerStates.Remove(pending.GameObjectId);
        }
    }

    private void ProcessPendingStrips()
    {
        if (_pendingStrips.Count == 0)
            return;

        var now = DateTime.UtcNow;
        for (var i = _pendingStrips.Count - 1; i >= 0; i--)
        {
            var pending = _pendingStrips[i];
            if (pending.StripAt > now)
                continue;

            _pendingStrips.RemoveAt(i);

            var target = FindCharacter(pending.GameObjectId);
            if (target is null)
                continue;

            if (!_glamourer.IsAvailable())
            {
                _context.PluginLog.Warning("Flash: Glamourer is not installed/loaded - cannot change gear.");
                continue;
            }

            // Snapshot the current state before stripping so it can be restored exactly.
            // Skip it while already altered, otherwise the true "before" state would be
            // overwritten with the already-stripped one.
            if (!_alteredCharacters.ContainsKey(pending.GameObjectId))
            {
                var savedState = _glamourer.CaptureState(target);
                if (savedState is not null)
                    _savedGlamourerStates[pending.GameObjectId] = savedState;
            }

            var stripped = _glamourer.StripAllGear(target, _settings.StripMode, _settings.EnabledSlots);
            if (!stripped)
                continue;

            _alteredCharacters[pending.GameObjectId] = pending.Entry.TriggerType;

            // Action entries have no animation state to poll, so duration is their only
            // way back to normal and is forced on.
            var useDuration = pending.Entry.UseDuration || pending.Entry.TriggerType == FlashTriggerType.Action;
            if (useDuration)
            {
                _pendingForcedReverts.Add(new PendingForcedRevert(
                    pending.GameObjectId,
                    DateTime.UtcNow.AddSeconds(pending.Entry.DurationSeconds)));
            }
        }
    }

    private FlashEntry? FindMatchById(ushort emoteId)
    {
        foreach (var entry in _settings.Entries)
        {
            if (entry.Enabled && entry.TriggerType == FlashTriggerType.Emote && entry.EmoteId == emoteId)
                return entry;
        }

        return null;
    }

    private FlashEntry? FindMatchByActionId(uint actionId)
    {
        foreach (var entry in _settings.Entries)
        {
            if (entry.Enabled && entry.TriggerType == FlashTriggerType.Action && entry.ActionId == actionId)
                return entry;
        }

        return null;
    }

    private FlashEntry? FindMatchByText(string messageText)
    {
        foreach (var entry in _settings.Entries)
        {
            if (entry.Enabled
                && entry.TriggerType == FlashTriggerType.Emote
                && !entry.LocalPlayerOnly
                && !string.IsNullOrWhiteSpace(entry.EmoteName)
                && messageText.Contains(entry.EmoteName, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }

    private ICharacter? FindCharacter(ulong gameObjectId)
    {
        foreach (var obj in _context.ObjectTable)
        {
            if (obj is ICharacter character && character.GameObjectId == gameObjectId)
                return character;
        }

        return null;
    }

    private ICharacter? FindCharacterByName(string name)
    {
        foreach (var obj in _context.ObjectTable)
        {
            if (obj is ICharacter character
                && string.Equals(character.Name.TextValue, name, StringComparison.Ordinal))
            {
                return character;
            }
        }

        return null;
    }

    private string ResolveEmoteName(uint id)
    {
        var sheet = _context.DataManager.GetExcelSheet<Emote>();
        var name = sheet?.GetRowOrDefault(id)?.Name.ExtractText();
        return string.IsNullOrEmpty(name) ? "(unknown)" : name;
    }

    private string ResolveActionName(uint id)
    {
        var sheet = _context.DataManager.GetExcelSheet<LuminaAction>();
        var name = sheet?.GetRowOrDefault(id)?.Name.ExtractText();
        return string.IsNullOrEmpty(name) ? "(unknown)" : name;
    }
}

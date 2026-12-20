using System;
using System.Collections.Generic;

namespace AzusSecretVault.Flash;

/// <summary>One locally detected emote or action with its exact id and resolved name.</summary>
internal readonly record struct FlashDebugEntry(DateTime Time, string Source, uint Id, string Name, bool Matched);

/// <summary>
/// Rolling log of every locally detected trigger, so exact ids can be found for manual
/// overrides. Shared between the game-thread hooks and the UI, therefore guarded by a lock.
/// </summary>
internal sealed class FlashDebugLog
{
    public const int MaxEntries = 200;

    private readonly List<FlashDebugEntry> _entries = [];
    private readonly object _gate = new();

    public int Count
    {
        get
        {
            lock (_gate)
                return _entries.Count;
        }
    }

    public void Add(string source, uint id, string name, bool matched)
    {
        lock (_gate)
        {
            _entries.Add(new FlashDebugEntry(DateTime.UtcNow, source, id, name, matched));
            while (_entries.Count > MaxEntries)
                _entries.RemoveAt(0);
        }
    }

    /// <summary>Returns a copy, newest first, so the UI can draw without holding the lock.</summary>
    public IReadOnlyList<FlashDebugEntry> Snapshot()
    {
        lock (_gate)
        {
            var copy = new List<FlashDebugEntry>(_entries.Count);
            for (var i = _entries.Count - 1; i >= 0; i--)
                copy.Add(_entries[i]);
            return copy;
        }
    }

    public void Clear()
    {
        lock (_gate)
            _entries.Clear();
    }
}

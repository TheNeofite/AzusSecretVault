using System;
using System.Collections.Generic;

namespace AzusSecretVault.Dropbox;

/// <summary>A small time-based replacement for ECommons' EzThrottler.</summary>
internal sealed class DropboxThrottler
{
    private readonly Dictionary<string, long> _nextAllowed = new(StringComparer.Ordinal);

    public bool Check(string key)
        => !_nextAllowed.TryGetValue(key, out var next) || Environment.TickCount64 >= next;

    public bool Throttle(string key, long milliseconds, bool rethrottle = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var now = Environment.TickCount64;
        if (!rethrottle && _nextAllowed.TryGetValue(key, out var next) && now < next)
            return false;

        _nextAllowed[key] = now + Math.Max(0, milliseconds);
        return true;
    }
}

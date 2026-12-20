using System;
using System.Collections.Generic;

namespace AzusSecretVault.PandorasBox;

/// <summary>
/// A frame-based rate limiter. Each named key is allowed once per configured interval,
/// replacing the throttler the original features used from ECommons.
/// </summary>
internal sealed class PandoraThrottle
{
    private readonly Dictionary<string, long> _nextAllowed = new(StringComparer.Ordinal);

    /// <summary>Returns true when the key may run now and starts its next interval.</summary>
    public bool Throttle(string key, int milliseconds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var now = Environment.TickCount64;
        if (_nextAllowed.TryGetValue(key, out var next) && now < next)
            return false;

        _nextAllowed[key] = now + milliseconds;
        return true;
    }

    /// <summary>Whether the key's interval has already elapsed.</summary>
    public bool Check(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return !_nextAllowed.TryGetValue(key, out var next) || Environment.TickCount64 >= next;
    }

    public void Reset(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _nextAllowed.Remove(key);
    }

    public void Clear() => _nextAllowed.Clear();
}

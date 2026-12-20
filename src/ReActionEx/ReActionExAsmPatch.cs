using AzusSecretVault.Core;
using Dalamud;
using Dalamud.Plugin.Services;
using System;

namespace AzusSecretVault.ReActionEx;

/// <summary>
/// An explicitly owned byte patch at a ReActionEX code location. The original bytes are
/// captured once and restored only while the bytes are still owned by this instance, so a
/// conflicting plugin's patch is never overwritten.
/// </summary>
internal sealed class ReActionExAsmPatch : IDisposable
{
    private readonly string _name;
    private readonly IPluginLog _log;
    private readonly byte[] _oldBytes;
    private readonly byte[] _newBytes;
    private readonly object _sync = new();
    private bool _enabled;
    private bool _abandoned;
    private bool _conflictLogged;
    private bool _disposed;

    public ReActionExAsmPatch(string name, nint address, byte[] newBytes, IPluginLog log)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(newBytes);
        ArgumentNullException.ThrowIfNull(log);

        _name = name;
        _log = log;
        Address = address;
        _newBytes = (byte[])newBytes.Clone();

        if (address == nint.Zero)
        {
            _oldBytes = [];
            return;
        }

        if (!SafeMemory.ReadBytes(address, _newBytes.Length, out var originalBytes))
            throw new InvalidOperationException($"Could not read the original bytes for the ReActionEX {_name} patch at 0x{address:X}.");

        _oldBytes = (byte[])originalBytes.Clone();
    }

    public nint Address { get; }

    public bool IsValid => Address != nint.Zero;

    public bool IsEnabled
    {
        get
        {
            lock (_sync)
                return _enabled;
        }
    }

    public void Enable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_sync)
        {
            if (_enabled || _abandoned || !IsValid)
                return;

            if (!SafeMemory.ReadBytes(Address, _newBytes.Length, out var currentBytes))
                return;

            if (currentBytes.AsSpan().SequenceEqual(_newBytes.AsSpan()))
            {
                // Already installed by someone else; do not claim ownership of their bytes.
                Abandon("already contains the target bytes");
                return;
            }

            if (!currentBytes.AsSpan().SequenceEqual(_oldBytes.AsSpan()))
            {
                Abandon("was changed by another component");
                return;
            }

            if (!SafeMemory.WriteBytes(Address, _newBytes))
                throw new InvalidOperationException($"Could not enable the ReActionEX {_name} patch at 0x{Address:X}.");

            _enabled = true;
        }
    }

    public void Disable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_sync)
        {
            if (!_enabled || !IsValid)
                return;

            if (!SafeMemory.ReadBytes(Address, _newBytes.Length, out var currentBytes))
            {
                _enabled = false;
                return;
            }

            if (!currentBytes.AsSpan().SequenceEqual(_newBytes.AsSpan()))
            {
                // The bytes no longer belong to this instance; leave them untouched.
                _enabled = false;
                Abandon("was changed by another component");
                return;
            }

            if (!SafeMemory.WriteBytes(Address, _oldBytes))
                throw new InvalidOperationException($"Could not restore the ReActionEX {_name} patch at 0x{Address:X}.");

            _enabled = false;
        }
    }

    public void Toggle(bool enable)
    {
        if (enable)
            Enable();
        else
            Disable();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            if (_enabled && IsValid)
            {
                try
                {
                    Disable();
                }
                finally
                {
                    _enabled = false;
                }
            }

            _disposed = true;
        }

        GC.SuppressFinalize(this);
    }

    private void Abandon(string reason)
    {
        _abandoned = true;
        if (_conflictLogged)
            return;

        _conflictLogged = true;
        _log.Warning($"ReActionEX: the {_name} patch at 0x{Address:X} {reason}; it was not overwritten.");
    }
}

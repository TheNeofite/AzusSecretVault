using Dalamud;
using System;

namespace AzusSecretVault.Cammy;

/// <summary>An explicitly owned assembly patch adapted from Hypostasis's AsmPatch.</summary>
internal sealed class CammyAsmPatch : IDisposable
{
    private readonly byte[] _newBytes;
    private readonly byte[] _oldBytes;
    private readonly object _ownershipLock = new();
    private bool _enabled;
    private bool _relinquished;
    private bool _disposed;

    public CammyAsmPatch(nint address, byte[] newBytes)
    {
        ArgumentNullException.ThrowIfNull(newBytes);
        ArgumentOutOfRangeException.ThrowIfEqual(address, nint.Zero);

        Address = address;
        _newBytes = (byte[])newBytes.Clone();

        if (!SafeMemory.ReadBytes(address, _newBytes.Length, out var originalBytes))
            throw new InvalidOperationException($"Could not read the original bytes at camera patch address 0x{address:X}.");

        _oldBytes = (byte[])originalBytes.Clone();
        if (_oldBytes.AsSpan().SequenceEqual(_newBytes.AsSpan()))
        {
            throw new InvalidOperationException(
                $"The camera patch address 0x{address:X} is already patched, so its original byte baseline cannot be established safely.");
        }
    }

    public nint Address { get; }

    public bool IsEnabled
    {
        get
        {
            lock (_ownershipLock)
                return _enabled;
        }
    }

    /// <summary>Whether ownership of the installed bytes was transferred to a conflicting plugin.</summary>
    public bool HasTransferredOwnership
    {
        get
        {
            lock (_ownershipLock)
                return _relinquished;
        }
    }

    public void Enable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_ownershipLock)
        {
            if (_enabled)
                return;

            if (_relinquished)
            {
                throw new InvalidOperationException(
                    $"The camera patch at address 0x{Address:X} must restore its original baseline before it can be enabled again.");
            }

            if (!SafeMemory.ReadBytes(Address, _newBytes.Length, out var currentBytes))
                throw new InvalidOperationException($"Could not inspect the camera patch address 0x{Address:X}.");

            // Byte equality is not ownership. If another component installed the same patch, this
            // instance must not claim it and later overwrite that component's baseline.
            if (!currentBytes.AsSpan().SequenceEqual(_oldBytes.AsSpan()))
            {
                throw new InvalidOperationException(
                    $"The camera patch address 0x{Address:X} is not at this instance's original byte baseline; " +
                    "its ownership cannot be established safely.");
            }

            if (!SafeMemory.WriteBytes(Address, _newBytes))
                throw new InvalidOperationException($"Could not enable the camera patch at address 0x{Address:X}.");

            _enabled = true;
        }
    }

    public void Disable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_ownershipLock)
        {
            if (!_enabled)
                return;

            RestoreOriginalBytesCore();
            _enabled = false;
        }
    }

    /// <summary>
    /// Transfers ownership of the installed bytes to a conflicting original plugin without
    /// restoring them. The vault normalizes the baseline only after that plugin has unloaded.
    /// </summary>
    public void Relinquish()
    {
        lock (_ownershipLock)
        {
            if (!_enabled)
                return;

            _enabled = false;
            _relinquished = true;
        }
    }

    /// <summary>
    /// Restores the byte baseline captured by this instance after a conflicting plugin unloaded.
    /// </summary>
    public void RestoreOriginalBytes()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_ownershipLock)
        {
            if (!_enabled && !_relinquished)
            {
                // The patch was never installed by this instance. Verify that the address still
                // has the expected baseline, but never claim or overwrite identical third-party bytes.
                if (!SafeMemory.ReadBytes(Address, _newBytes.Length, out var currentBytes))
                    throw new InvalidOperationException($"Could not inspect the camera patch at address 0x{Address:X}.");

                if (!currentBytes.AsSpan().SequenceEqual(_oldBytes.AsSpan()))
                {
                    throw new InvalidOperationException(
                        $"The camera patch at address 0x{Address:X} is owned by another component and was not overwritten.");
                }

                return;
            }

            RestoreOriginalBytesCore();
            _enabled = false;
            _relinquished = false;
        }
    }

    public void Toggle()
    {
        if (IsEnabled)
            Disable();
        else
            Enable();
    }

    /// <summary>Creates the durable recovery record required before ownership is transferred.</summary>
    public CammyPatchRecoveryState CreateRecoveryState()
    {
        lock (_ownershipLock)
        {
            if (!_enabled)
            {
                throw new InvalidOperationException(
                    $"The camera patch at address 0x{Address:X} is not enabled and cannot be transferred.");
            }

            return new CammyPatchRecoveryState(Environment.ProcessId, Address, _oldBytes, _newBytes);
        }
    }

    public void Dispose()
    {
        lock (_ownershipLock)
        {
            if (_disposed)
                return;

            if (_enabled)
                RestoreOriginalBytesCore();

            _enabled = false;
            _disposed = true;
        }

        GC.SuppressFinalize(this);
    }

    private void RestoreOriginalBytesCore()
    {
        var currentBytes = new byte[_newBytes.Length];
        if (!SafeMemory.ReadBytes(Address, currentBytes.Length, out currentBytes))
            throw new InvalidOperationException($"Could not inspect the camera patch at address 0x{Address:X}.");

        if (currentBytes.AsSpan().SequenceEqual(_oldBytes.AsSpan()))
            return;

        if (!currentBytes.AsSpan().SequenceEqual(_newBytes.AsSpan()))
        {
            throw new InvalidOperationException(
                $"The camera patch at address 0x{Address:X} was changed by another component. " +
                "It was not overwritten during cleanup.");
        }

        if (!SafeMemory.WriteBytes(Address, _oldBytes))
            throw new InvalidOperationException($"Could not restore the camera patch at address 0x{Address:X}.");
    }
}

using Dalamud;
using System;

namespace AzusSecretVault.Bdth;

/// <summary>
/// An explicitly owned byte patch for a BDTH code location. The original bytes are captured
/// before the patch can be enabled and are restored only while the bytes are still owned.
/// </summary>
internal sealed class BdthCodePatch : IDisposable
{
    private readonly string _name;
    private readonly byte[] _oldBytes;
    private readonly byte[] _newBytes;
    private readonly object _ownershipLock = new();
    private bool _enabled;
    private bool _disposed;

    public BdthCodePatch(string name, nint address, byte[] newBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(newBytes);
        ArgumentOutOfRangeException.ThrowIfEqual(address, nint.Zero);
        if (newBytes.Length == 0)
            throw new ArgumentException("Patch bytes must not be empty.", nameof(newBytes));

        _name = name;
        Address = address;
        _newBytes = (byte[])newBytes.Clone();

        if (!SafeMemory.ReadBytes(address, _newBytes.Length, out var originalBytes))
            throw new InvalidOperationException($"Could not read the original bytes for BDTH {_name} at 0x{address:X}.");

        _oldBytes = (byte[])originalBytes.Clone();
        if (_oldBytes.AsSpan().SequenceEqual(_newBytes.AsSpan()))
        {
            throw new InvalidOperationException(
                $"The BDTH {_name} location at 0x{address:X} already contains the target bytes, so ownership cannot be established safely.");
        }
    }

    public nint Address { get; }

    public byte[] OriginalBytes => (byte[])_oldBytes.Clone();

    public byte[] PatchedBytes => (byte[])_newBytes.Clone();

    public bool IsEnabled
    {
        get
        {
            lock (_ownershipLock)
                return _enabled;
        }
    }

    public void Enable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_ownershipLock)
        {
            if (_enabled)
                return;

            if (!SafeMemory.ReadBytes(Address, _newBytes.Length, out var currentBytes))
                throw new InvalidOperationException($"Could not inspect the BDTH {_name} location at 0x{Address:X}.");

            if (!currentBytes.AsSpan().SequenceEqual(_oldBytes.AsSpan()))
            {
                throw new InvalidOperationException(
                    $"The BDTH {_name} location at 0x{Address:X} was changed by another component; ownership could not be established.");
            }

            if (!SafeMemory.WriteBytes(Address, _newBytes))
                throw new InvalidOperationException($"Could not enable the BDTH {_name} patch at 0x{Address:X}.");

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
    /// Restores the original bytes even when this patch has already been marked disabled.
    /// This is used when handing ownership back after a conflict with the original plugin.
    /// </summary>
    public void RestoreBaseline()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_ownershipLock)
        {
            RestoreOriginalBytesCore();
            _enabled = false;
        }
    }

    /// <summary>
    /// Gives up ownership of the location without writing any bytes. Used when the original
    /// BDTH plugin becomes active and may already have written the same patch bytes; the
    /// baseline is restored only after that plugin has unloaded again.
    /// </summary>
    public void Relinquish()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_ownershipLock)
            _enabled = false;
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
        if (!SafeMemory.ReadBytes(Address, _newBytes.Length, out var currentBytes))
            throw new InvalidOperationException($"Could not inspect the BDTH {_name} patch at 0x{Address:X}.");

        if (currentBytes.AsSpan().SequenceEqual(_oldBytes.AsSpan()))
            return;

        if (!currentBytes.AsSpan().SequenceEqual(_newBytes.AsSpan()))
        {
            throw new InvalidOperationException(
                $"The BDTH {_name} patch at 0x{Address:X} was changed by another component and was not overwritten.");
        }

        if (!SafeMemory.WriteBytes(Address, _oldBytes))
            throw new InvalidOperationException($"Could not restore the BDTH {_name} patch at 0x{Address:X}.");
    }
}

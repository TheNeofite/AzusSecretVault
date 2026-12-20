using AzusSecretVault.Core;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.Bdth;

/// <summary>
/// Owns the Place Anywhere and Showcase Anywhere byte patches from BDTHPlugin 1.7.4.2.
/// </summary>
internal sealed class BdthPlacementPatches : IDisposable
{
    private readonly List<BdthCodePatch> _patches = [];
    private readonly ModuleContext _context;
    private bool _disposed;

    public BdthPlacementPatches(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        try
        {
            var scanner = context.SigScanner;
            _patches.Add(new BdthCodePatch(
                "place-anywhere",
                scanner.ScanText("C6 83 ?? ?? 00 00 00 0F 29 44 24") + 6,
                [0x01]));
            _patches.Add(new BdthCodePatch(
                "wall-anywhere",
                scanner.ScanText("48 85 C0 74 ?? C6 87 ?? ?? 00 00 00") + 11,
                [0x01]));
            _patches.Add(new BdthCodePatch(
                "wallmount-anywhere",
                scanner.ScanText("C6 87 83 01 00 00 00 48 83 C4") + 6,
                [0x01]));

            // The show-case patches replace the original instructions with NOPs. Capture their
            // exact lengths through BdthCodePatch before the first write.
            _patches.Add(new BdthCodePatch(
                "showcase-place",
                scanner.ScanText("C6 87 ?? ?? 00 00 00 48 8B BC 24 ?? ?? ?? ?? 48"),
                Enumerable.Repeat((byte)0x90, 7).ToArray()));
            _patches.Add(new BdthCodePatch(
                "showcase-rotate",
                scanner.ScanText("88 87 ?? ?? 00 00 0F 28 74 24 ?? 48 8B"),
                Enumerable.Repeat((byte)0x90, 6).ToArray()));

            IsAvailable = true;
        }
#pragma warning disable CA1031 // A signature mismatch must leave the rest of BDTH usable.
        catch (Exception ex)
        {
            IsAvailable = false;
            DisposePatches();
            context.PluginLog.Error(
                ex,
                "BDTH Place Anywhere patches are unavailable in the current game build.");
        }
#pragma warning restore CA1031
    }

    public bool IsAvailable { get; }

    public bool IsEnabled
        => IsAvailable && _patches.All(patch => patch.IsEnabled);

    public void SetEnabled(bool enabled)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsAvailable)
        {
            if (enabled)
            {
                throw new InvalidOperationException(
                    "BDTH Place Anywhere patches are unavailable in the current game build.");
            }

            return;
        }

        if (enabled)
        {
            EnableAll();
            return;
        }

        DisableAll();
    }

    /// <summary>Ensures every owned location contains its original bytes.</summary>
    public void RestoreBaseline()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsAvailable)
            return;

        var errors = new List<Exception>();
        foreach (var patch in _patches)
        {
            try
            {
                patch.RestoreBaseline();
            }
#pragma warning disable CA1031 // Every patch baseline must be checked before reporting failure.
            catch (Exception ex)
            {
                errors.Add(ex);
            }
#pragma warning restore CA1031
        }

        if (errors.Count > 0)
            throw new AggregateException("One or more BDTH patches could not be restored.", errors);
    }

    public void Relinquish()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var patch in _patches)
            patch.Relinquish();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        Exception? failure = null;
        try
        {
            DisableAll();
        }
#pragma warning disable CA1031 // Disposal still has to release the remaining patch objects.
        catch (Exception ex)
        {
            failure = ex;
        }
#pragma warning restore CA1031

        try
        {
            DisposePatches();
        }
#pragma warning disable CA1031 // Disposal has to continue and report the collected patch cleanup failure.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            failure = failure is null
                ? ex
                : new AggregateException("BDTH patch disposal failed.", failure, ex);
        }

        _disposed = true;
        if (failure is not null)
            throw failure;
    }

    private void EnableAll()
    {
        var enabled = new List<BdthCodePatch>();
        try
        {
            foreach (var patch in _patches)
            {
                patch.Enable();
                enabled.Add(patch);
            }
        }
        catch (Exception ex)
        {
            var rollbackErrors = new List<Exception>();
            for (var i = enabled.Count - 1; i >= 0; i--)
            {
                try
                {
                    enabled[i].Disable();
                }
#pragma warning disable CA1031 // A failed enable must roll back every already patched location.
                catch (Exception rollbackError)
                {
                    rollbackErrors.Add(rollbackError);
                }
#pragma warning restore CA1031
            }

            if (rollbackErrors.Count > 0)
            {
                rollbackErrors.Insert(0, ex);
                throw new AggregateException("BDTH patch enabling failed and its rollback was incomplete.", rollbackErrors);
            }

            throw;
        }
    }

    private void DisableAll()
    {
        if (!IsAvailable)
            return;

        var errors = new List<Exception>();
        foreach (var patch in _patches)
        {
            try
            {
                patch.Disable();
            }
#pragma warning disable CA1031 // Every patch must be restored before reporting failure.
            catch (Exception ex)
            {
                errors.Add(ex);
            }
#pragma warning restore CA1031
        }

        if (errors.Count > 0)
            throw new AggregateException("One or more BDTH patches could not be restored.", errors);
    }

    private void DisposePatches()
    {
        var errors = new List<Exception>();
        for (var i = _patches.Count - 1; i >= 0; i--)
        {
            try
            {
                _patches[i].Dispose();
            }
#pragma warning disable CA1031 // Every patch object must be disposed even if an earlier one fails.
            catch (Exception ex)
            {
                errors.Add(ex);
            }
#pragma warning restore CA1031
        }

        _patches.Clear();
        if (errors.Count > 0)
        {
            _context.PluginLog.Error(
                new AggregateException("BDTH patch cleanup failed.", errors),
                "One or more BDTH patches could not be disposed.");
        }
    }
}

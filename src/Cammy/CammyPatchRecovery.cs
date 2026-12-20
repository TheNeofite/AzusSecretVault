using AzusSecretVault.Core;
using Dalamud;
using Newtonsoft.Json.Linq;
using System;
using System.Globalization;
using System.Linq;

namespace AzusSecretVault.Cammy;

/// <summary>A durable description of the collision patch that was handed to the original plugin.</summary>
internal sealed class CammyPatchRecoveryState
{
    public CammyPatchRecoveryState(int processId, nint address, byte[] oldBytes, byte[] newBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(processId, 1);
        ArgumentOutOfRangeException.ThrowIfEqual(address, nint.Zero);
        ArgumentNullException.ThrowIfNull(oldBytes);
        ArgumentNullException.ThrowIfNull(newBytes);

        if (oldBytes.Length == 0 || oldBytes.Length != newBytes.Length)
            throw new ArgumentException("The camera patch byte arrays must have the same non-zero length.", nameof(oldBytes));

        ProcessId = processId;
        Address = address;
        OldBytes = (byte[])oldBytes.Clone();
        NewBytes = (byte[])newBytes.Clone();
    }

    public int ProcessId { get; }
    public nint Address { get; }
    public byte[] OldBytes { get; }
    public byte[] NewBytes { get; }

    public JObject ToJson()
        => new()
        {
            [nameof(ProcessId)] = ProcessId,
            [nameof(Address)] = $"0x{Address:X16}",
            [nameof(OldBytes)] = Convert.ToBase64String(OldBytes),
            [nameof(NewBytes)] = Convert.ToBase64String(NewBytes),
        };

    public static bool TryParse(JToken? token, out CammyPatchRecoveryState? state)
    {
        state = null;
        if (token is not JObject source)
            return false;

        try
        {
            var processId = source.Value<int?>("ProcessId") ?? 0;
            var addressText = source.Value<string>("Address");
            var oldBytesText = source.Value<string>("OldBytes");
            var newBytesText = source.Value<string>("NewBytes");
            if (processId < 1
                || string.IsNullOrWhiteSpace(addressText)
                || string.IsNullOrWhiteSpace(oldBytesText)
                || string.IsNullOrWhiteSpace(newBytesText))
            {
                return false;
            }

            var hexAddress = addressText.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? addressText[2..]
                : addressText;
            if (!nint.TryParse(hexAddress, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var address)
                || address == nint.Zero)
            {
                return false;
            }

            var oldBytes = Convert.FromBase64String(oldBytesText);
            var newBytes = Convert.FromBase64String(newBytesText);
            if (oldBytes.Length == 0 || oldBytes.Length != newBytes.Length)
                return false;

            state = new CammyPatchRecoveryState(processId, address, oldBytes, newBytes);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or InvalidCastException)
        {
            // Hand-edited or partially written recovery JSON must never prevent the whole vault
            // from loading. The caller keeps the invalid record for diagnosis and manual repair.
            state = null;
            return false;
        }
    }
}

/// <summary>
/// Persists and restores the camera-collision baseline while ownership is temporarily held by
/// the original Cammy plugin.
/// </summary>
internal static class CammyPatchRecovery
{
    private const string StateKey = "camera-collision-patch";
    private const string ClearOnlyKey = "ClearOnly";

    /// <summary>
    /// Marks an in-memory record whose native baseline has already been restored. Until the
    /// marker itself can be saved as cleared, global plugin events must not restore it again.
    /// </summary>
    public static void MarkClearOnly(ModuleConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.RecoveryState?[StateKey] is JObject state)
            state[ClearOnlyKey] = true;
    }

    public static void Persist(
        ModuleConfiguration configuration,
        CammyPatchRecoveryState state,
        Func<bool> saveConfiguration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(saveConfiguration);

        var previousRecoveryState = configuration.RecoveryState;
        var previousToken = previousRecoveryState?[StateKey];
        var recoveryState = configuration.EnsureRecoveryState();
        recoveryState[StateKey] = state.ToJson();

        var saved = false;
        try
        {
            saved = saveConfiguration();
        }
        catch
        {
            RestorePreviousToken();
            throw;
        }

        if (saved)
            return;

        RestorePreviousToken();
        throw new InvalidOperationException(
            "The camera collision recovery state could not be saved. Ownership was not transferred.");

        void RestorePreviousToken()
        {
            if (previousRecoveryState is null)
            {
                recoveryState.Remove(StateKey);
                if (!recoveryState.Properties().Any())
                    configuration.ClearRecoveryState();
            }
            else if (previousToken is null)
            {
                previousRecoveryState.Remove(StateKey);
            }
            else
            {
                previousRecoveryState[StateKey] = previousToken;
            }
        }
    }

    /// <summary>
    /// Restores a persisted baseline when the original plugin is no longer active.
    /// </summary>
    /// <returns>True when no state remains or the baseline was restored successfully.</returns>
    public static bool TryRestore(
        ModuleConfiguration configuration,
        Func<bool> saveConfiguration,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(saveConfiguration);

        error = null;
        var token = configuration.RecoveryState?[StateKey];
        if (token is null)
            return true;

        if (!CammyPatchRecoveryState.TryParse(token, out var state) || state is null)
        {
            error = "The persisted camera collision recovery state is invalid.";
            return false;
        }

        // The native baseline was already restored and the vault may deliberately have enabled
        // its patch again. In this state only the durable marker remains to be removed.
        if (IsClearOnly(token))
            return Clear(configuration, saveConfiguration, out error);

        // Native addresses do not survive a game-process restart. The old process is gone, so
        // its patch no longer exists and only the stale recovery record needs to be removed.
        if (state.ProcessId != Environment.ProcessId)
        {
            MarkClearOnly(configuration);
            return Clear(configuration, saveConfiguration, out error);
        }

        if (!SafeMemory.ReadBytes(state.Address, state.NewBytes.Length, out var currentBytes))
        {
            error = $"The camera collision recovery address 0x{state.Address:X} could not be read.";
            return false;
        }

        if (!currentBytes.AsSpan().SequenceEqual(state.NewBytes.AsSpan()))
        {
            if (!currentBytes.AsSpan().SequenceEqual(state.OldBytes.AsSpan()))
            {
                error = $"The camera collision recovery address 0x{state.Address:X} was changed by another component.";
                return false;
            }

            MarkClearOnly(configuration);
            return Clear(configuration, saveConfiguration, out error);
        }

        if (!SafeMemory.WriteBytes(state.Address, state.OldBytes))
        {
            error = $"The camera collision baseline at 0x{state.Address:X} could not be restored.";
            return false;
        }

        MarkClearOnly(configuration);
        return Clear(configuration, saveConfiguration, out error);
    }

    private static bool IsClearOnly(JToken token)
        => token is JObject state
            && state[ClearOnlyKey]?.Type == JTokenType.Boolean
            && state.Value<bool>(ClearOnlyKey);

    public static bool Clear(
        ModuleConfiguration configuration,
        Func<bool> saveConfiguration,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(saveConfiguration);

        error = null;
        var recoveryState = configuration.RecoveryState;
        var token = recoveryState?[StateKey];
        if (recoveryState is null || token is null)
            return true;

        recoveryState.Remove(StateKey);
        if (!recoveryState.Properties().Any())
            configuration.ClearRecoveryState();

        var saved = false;
        try
        {
            saved = saveConfiguration();
        }
        catch
        {
            RestorePreviousToken();
            throw;
        }

        if (saved)
            return true;

        RestorePreviousToken();
        error = "The completed camera collision recovery state could not be removed from the saved configuration.";
        return false;

        void RestorePreviousToken()
        {
            // EnsureRecoveryState also handles the case where ClearRecoveryState removed an
            // otherwise empty object. A later save can therefore never silently lose the retry.
            configuration.EnsureRecoveryState()[StateKey] = token;
        }
    }
}

using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using Glamourer.Api.IpcSubscribers;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace AzusSecretVault.Flash;

/// <summary>
/// Glamourer IPC used by the Flash module: stripping the selected slots and restoring the
/// captured state afterwards. Gear is restored slot by slot through SetItem so that
/// customization overrides and weapon slots are never touched.
/// </summary>
internal sealed class FlashGlamourer
{
    private readonly IPluginLog _log;
    private readonly ApiVersion _apiVersion;
    private readonly SetItem _setItem;
    private readonly RevertState _revertState;
    private readonly GetStateBase64 _getStateBase64;
    private readonly ApplyState _applyState;
    private Dictionary<ApiEquipSlot, uint>? _emperorsSetItemIds;

    // Item names as they appear in Lumina's Item sheet. Resolved to real item ids at runtime
    // so a wrong hardcoded id cannot silently equip the wrong item.
    private static readonly Dictionary<ApiEquipSlot, string> EmperorsSetItemNames =
        new()
        {
            [ApiEquipSlot.Head] = "The Emperor's New Hat",
            [ApiEquipSlot.Body] = "The Emperor's New Robe",
            [ApiEquipSlot.Hands] = "The Emperor's New Gloves",
            [ApiEquipSlot.Legs] = "The Emperor's New Breeches",
            [ApiEquipSlot.Feet] = "The Emperor's New Boots",
            [ApiEquipSlot.Ears] = "The Emperor's New Earrings",
            [ApiEquipSlot.Neck] = "The Emperor's New Necklace",
            [ApiEquipSlot.Wrists] = "The Emperor's New Bracelet",
            [ApiEquipSlot.RFinger] = "The Emperor's New Ring",
            [ApiEquipSlot.LFinger] = "The Emperor's New Ring",
        };

    public FlashGlamourer(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(log);

        _log = log;
        _apiVersion = new ApiVersion(pluginInterface);
        _setItem = new SetItem(pluginInterface);
        _revertState = new RevertState(pluginInterface);
        _getStateBase64 = new GetStateBase64(pluginInterface);
        _applyState = new ApplyState(pluginInterface);
    }

    /// <summary>Returns false if Glamourer is not installed/loaded or the IPC is not ready.</summary>
    public bool IsAvailable()
    {
        try
        {
            var (major, _) = _apiVersion.Invoke();
            return major >= 1;
        }
#pragma warning disable CA1031 // An unavailable IPC must never break the module.
        catch (Exception)
        {
            return false;
        }
#pragma warning restore CA1031
    }

    /// <summary>Looks up each Emperor's New Set item by name and caches the resulting ids.</summary>
    public void ResolveEmperorsSetItemIds(IDataManager dataManager)
    {
        ArgumentNullException.ThrowIfNull(dataManager);
        if (_emperorsSetItemIds is not null)
            return;

        var sheet = dataManager.GetExcelSheet<Item>();
        if (sheet is null)
        {
            _log.Warning("Flash: the Item sheet is unavailable; Emperor's Set mode has no items to equip.");
            _emperorsSetItemIds = [];
            return;
        }

        var resolved = new Dictionary<ApiEquipSlot, uint>();
        foreach (var (slot, itemName) in EmperorsSetItemNames)
        {
            var row = sheet.FirstOrDefault(item =>
                string.Equals(item.Name.ExtractText(), itemName, StringComparison.OrdinalIgnoreCase));
            if (row.RowId != 0)
                resolved[slot] = row.RowId;
            else
                _log.Warning($"Flash: item '{itemName}' was not found; {slot} is skipped in Emperor's Set mode.");
        }

        _emperorsSetItemIds = resolved;
        _log.Information($"Flash: resolved {resolved.Count}/{EmperorsSetItemNames.Count} Emperor's Set items.");
    }

    /// <summary>Sets every selected slot according to the mode. Attempts all slots even after a failure.</summary>
    public bool StripAllGear(
        ICharacter target,
        FlashStripMode mode,
        IEnumerable<ApiEquipSlot> slots,
        uint lockKey = 0,
        Action<string>? onSlotResult = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(slots);

        var allSucceeded = true;
        foreach (var slot in slots)
        {
            var itemId = 0u;
            if (mode == FlashStripMode.EmperorsSet
                && _emperorsSetItemIds is not null
                && _emperorsSetItemIds.TryGetValue(slot, out var resolvedId))
            {
                itemId = resolvedId;
            }

            try
            {
                // Stains must be a List<byte>, not byte[]: Dalamud round-trips mismatched IPC
                // arguments through JSON and Newtonsoft serializes byte[] as base64.
                var result = _setItem.Invoke(target.ObjectIndex, slot, itemId, new List<byte> { 0, 0 }, lockKey);

                if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
                {
                    _log.Warning($"Flash: Glamourer.SetItem({slot}) returned {result}");
                    onSlotResult?.Invoke($"{slot}: FAILED ({result})");
                    allSucceeded = false;
                }
                else
                {
                    onSlotResult?.Invoke($"{slot}: ok ({result}, item {itemId})");
                }
            }
#pragma warning disable CA1031 // One bad slot must not leave the character half-dressed.
            catch (Exception ex)
            {
                _log.Error(ex, $"Flash: Glamourer.SetItem failed for slot {slot}");
                onSlotResult?.Invoke($"{slot}: EXCEPTION ({ex.GetType().Name}: {ex.Message})");
                allSucceeded = false;
            }
#pragma warning restore CA1031
        }

        return allSucceeded;
    }

    /// <summary>Decodes a Glamourer base64 state string into its underlying JSON.</summary>
    public static string? DecodeState(string base64State, out string? error)
    {
        error = null;
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64State);
        }
        catch (FormatException ex)
        {
            error = $"Base64 decode failed: {ex.Message}";
            return null;
        }

        // The payload is a short prefix followed by a standard gzip stream. Search for the
        // gzip magic instead of assuming a fixed prefix length.
        var gzipStart = -1;
        for (var i = 0; i < bytes.Length - 1; i++)
        {
            if (bytes[i] == 0x1F && bytes[i + 1] == 0x8B)
            {
                gzipStart = i;
                break;
            }
        }

        if (gzipStart < 0)
        {
            error = $"No gzip header (1F 8B) found in {bytes.Length} bytes. " +
                    $"First 16 bytes: {Convert.ToHexString(bytes, 0, Math.Min(16, bytes.Length))}";
            return null;
        }

        try
        {
            using var input = new MemoryStream(bytes, gzipStart, bytes.Length - gzipStart);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            return Encoding.UTF8.GetString(output.ToArray());
        }
#pragma warning disable CA1031 // A corrupt state string must fall back to the next restore tier.
        catch (Exception ex)
        {
            error = $"Found the gzip header at offset {gzipStart} but decompression failed: {ex.Message}";
            return null;
        }
#pragma warning restore CA1031
    }

    /// <summary>Diagnostic wrapper for the dump-state command; never returns null.</summary>
    public static string DecodeStateForDiagnostics(string base64State)
    {
        var decoded = DecodeState(base64State, out var error);
        return decoded ?? $"Flash: {error}";
    }

    /// <summary>Restores the selected slots from a previously captured state string via SetItem.</summary>
    public bool RestoreGearFromState(
        ICharacter target,
        string state,
        IEnumerable<ApiEquipSlot> slots,
        uint lockKey = 0,
        Action<string>? onSlotResult = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(slots);

        var json = DecodeState(state, out var decodeError);
        if (json is null)
        {
            _log.Warning($"Flash: could not decode the captured state for restore: {decodeError}");
            return false;
        }

        GlamourerStateRoot? root;
        try
        {
            root = JsonSerializer.Deserialize<GlamourerStateRoot>(json);
        }
#pragma warning disable CA1031 // A schema change must fall back to the next restore tier.
        catch (Exception ex)
        {
            _log.Warning($"Flash: could not parse the captured state JSON: {ex.Message}");
            return false;
        }
#pragma warning restore CA1031

        if (root?.Equipment is null)
        {
            _log.Warning("Flash: the captured state had no Equipment section.");
            return false;
        }

        var allSucceeded = true;
        foreach (var slot in slots)
        {
            var slotData = GetSlotData(root.Equipment, slot);
            if (slotData is null)
            {
                _log.Warning($"Flash: the captured state has no data for slot {slot}; leaving it unchanged.");
                onSlotResult?.Invoke($"{slot}: no data in the captured state, skipped");
                allSucceeded = false;
                continue;
            }

            try
            {
                var result = _setItem.Invoke(
                    target.ObjectIndex,
                    slot,
                    slotData.ItemId,
                    new List<byte> { slotData.Stain, slotData.Stain2 },
                    lockKey);

                if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
                {
                    _log.Warning($"Flash: Glamourer.SetItem({slot}) during restore returned {result}");
                    onSlotResult?.Invoke($"{slot}: FAILED ({result})");
                    allSucceeded = false;
                }
                else
                {
                    onSlotResult?.Invoke($"{slot}: ok ({result}, item {slotData.ItemId})");
                }
            }
#pragma warning disable CA1031 // One bad slot must not block the remaining restores.
            catch (Exception ex)
            {
                _log.Error(ex, $"Flash: Glamourer.SetItem failed during restore for slot {slot}");
                onSlotResult?.Invoke($"{slot}: EXCEPTION ({ex.GetType().Name}: {ex.Message})");
                allSucceeded = false;
            }
#pragma warning restore CA1031
        }

        return allSucceeded;
    }

    /// <summary>Captures the character's full current Glamourer state as an opaque string.</summary>
    public string? CaptureState(ICharacter target, uint lockKey = 0)
    {
        ArgumentNullException.ThrowIfNull(target);

        try
        {
            var (ec, state) = _getStateBase64.Invoke(target.ObjectIndex, lockKey);
            if (ec != GlamourerApiEc.Success || string.IsNullOrEmpty(state))
            {
                _log.Warning($"Flash: Glamourer.GetStateBase64 returned {ec}");
                return null;
            }

            return state;
        }
#pragma warning disable CA1031 // A failed capture must not break the trigger handling.
        catch (Exception ex)
        {
            _log.Error(ex, "Flash: Glamourer.GetStateBase64 failed");
            return null;
        }
#pragma warning restore CA1031
    }

    /// <summary>Fallback tier 2: restores a state string through Glamourer's own ApplyState.</summary>
    public bool RestoreState(ICharacter target, string state, uint lockKey = 0)
    {
        ArgumentNullException.ThrowIfNull(target);

        try
        {
            var result = _applyState.Invoke(
                state,
                target.ObjectIndex,
                lockKey,
                ApplyFlag.Once | ApplyFlag.Equipment | ApplyFlag.Customization);

            if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
            {
                _log.Warning($"Flash: Glamourer.ApplyState returned {result}");
                return false;
            }

            return true;
        }
#pragma warning disable CA1031 // A failed fallback must reach the final revert tier.
        catch (Exception ex)
        {
            _log.Error(ex, "Flash: Glamourer.ApplyState failed");
            return false;
        }
#pragma warning restore CA1031
    }

    /// <summary>Fallback tier 3: reverts the actor to its real equipped gear.</summary>
    public bool Revert(ICharacter target, uint lockKey = 0)
    {
        ArgumentNullException.ThrowIfNull(target);

        try
        {
            var result = _revertState.Invoke(target.ObjectIndex, lockKey);
            if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
            {
                _log.Warning($"Flash: Glamourer.RevertState returned {result}");
                return false;
            }

            return true;
        }
#pragma warning disable CA1031 // The last restore tier must still not break the caller.
        catch (Exception ex)
        {
            _log.Error(ex, "Flash: Glamourer.RevertState failed");
            return false;
        }
#pragma warning restore CA1031
    }

    private static GlamourerStateEquipmentSlot? GetSlotData(GlamourerStateEquipment equipment, ApiEquipSlot slot) => slot switch
    {
        ApiEquipSlot.Head => equipment.Head,
        ApiEquipSlot.Body => equipment.Body,
        ApiEquipSlot.Hands => equipment.Hands,
        ApiEquipSlot.Legs => equipment.Legs,
        ApiEquipSlot.Feet => equipment.Feet,
        ApiEquipSlot.Ears => equipment.Ears,
        ApiEquipSlot.Neck => equipment.Neck,
        ApiEquipSlot.Wrists => equipment.Wrists,
        ApiEquipSlot.RFinger => equipment.RFinger,
        ApiEquipSlot.LFinger => equipment.LFinger,
        _ => null,
    };

    // Minimal JSON model matching only the fields Flash reads from a decoded state dump.
    // Property names match the real JSON keys exactly (PascalCase).
    private sealed class GlamourerStateRoot
    {
        public GlamourerStateEquipment? Equipment { get; set; }
    }

    private sealed class GlamourerStateEquipment
    {
        public GlamourerStateEquipmentSlot? Head { get; set; }
        public GlamourerStateEquipmentSlot? Body { get; set; }
        public GlamourerStateEquipmentSlot? Hands { get; set; }
        public GlamourerStateEquipmentSlot? Legs { get; set; }
        public GlamourerStateEquipmentSlot? Feet { get; set; }
        public GlamourerStateEquipmentSlot? Ears { get; set; }
        public GlamourerStateEquipmentSlot? Neck { get; set; }
        public GlamourerStateEquipmentSlot? Wrists { get; set; }
        public GlamourerStateEquipmentSlot? RFinger { get; set; }
        public GlamourerStateEquipmentSlot? LFinger { get; set; }
    }

    private sealed class GlamourerStateEquipmentSlot
    {
        public uint ItemId { get; set; }
        public byte Stain { get; set; }
        public byte Stain2 { get; set; }
    }
}

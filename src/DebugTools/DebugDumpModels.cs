// Adapted from DalamudDebugTools (Neofite), https://github.com/Neofite/DalamudDebugTools.
// Reviewed local source snapshot: 2026-12-17, assembly version 1.0.0.0.
// The debug tools are embedded as a Diagnostics card of Azu's Secret Vault instead of a
// separate plugin window. Dumps are written to the vault's own DebugDumps directory.
#pragma warning disable CA1002 // Mutable DTO lists are part of the JSON dump format.
#pragma warning disable CA2227 // Collection setters are required for Json.NET serialization.
namespace AzusSecretVault.DebugTools;

/// <summary>Controls which parts of an add-on are included in a debug dump.</summary>
public sealed class AddonDumpOptions
{
    public bool IncludeBasicInfo { get; set; } = true;
    public bool IncludeAtkValues { get; set; } = true;
    public bool IncludeNodes { get; set; } = true;
    public bool RecursiveChildren { get; set; }
    public int MaxValues { get; set; } = 200;
    public int MaxDepth { get; set; } = 5;
    public int MaxNodes { get; set; } = 100;
}

/// <summary>The result of one debug dump.</summary>
public sealed record DumpResult(
    string Type,
    string Name,
    DateTime Timestamp,
    string Json,
    Dictionary<string, object?> Summary);

/// <summary>One captured native UI event (read-only observation of AtkEventListener.ReceiveEvent).</summary>
public sealed class UiTraceRecord
{
    public string Time { get; set; } = "";
    public string Listener { get; set; } = "";
    public string ListenerLabel { get; set; } = "";
    public string EventType { get; set; } = "";
    public int EventTypeId { get; set; }
    public int EventParam { get; set; }
    public TraceAtkEvent? AtkEvent { get; set; }
    public string? EventDataHex { get; set; }
    public Dictionary<string, object?>? EventDataView { get; set; }
}

/// <summary>A serializable view of one native AtkEvent.</summary>
public sealed class TraceAtkEvent
{
    public string Node { get; set; } = "";
    public uint NodeId { get; set; }
    public string Target { get; set; } = "";
    public string Listener { get; set; } = "";
    public uint Param { get; set; }
    public string NextEvent { get; set; } = "";
    public string StateEventType { get; set; } = "";
    public byte StateReturnFlags { get; set; }
    public string StateFlags { get; set; } = "";
}

/// <summary>
/// One entry of the unified automation log timeline (add-on lifecycle event or native UI event).
/// </summary>
public sealed class AutomationLogEntry
{
    public string Time { get; set; } = "";
    public long Seq { get; set; }

    /// <summary>"AddonEvent" (Dalamud AddonLifecycle) or "UiEvent" (AtkEventListener.ReceiveEvent detour).</summary>
    public string Kind { get; set; } = "";

    /// <summary>Lifecycle event name (e.g. PostOpen) or native event type name (e.g. ListItemClick).</summary>
    public string Event { get; set; } = "";

    /// <summary>Add-on name (AddonEvent) or listener label (UiEvent).</summary>
    public string Source { get; set; } = "";

    public string? Address { get; set; }
    public bool? Visible { get; set; }
    public bool? Ready { get; set; }

    /// <summary>Native AtkEventType name for AddonReceiveEvent entries.</summary>
    public string? AtkEventType { get; set; }
    public int? EventTypeId { get; set; }
    public int? EventParam { get; set; }

    public TraceAtkEvent? AtkEvent { get; set; }
    public string? EventDataHex { get; set; }
    public Dictionary<string, object?>? EventData { get; set; }

    public IReadOnlyList<AtkValueRecord>? AtkValues { get; set; }
    public Dictionary<string, object?>? Extra { get; set; }
}

/// <summary>One add-on value read from the game.</summary>
public sealed class AtkValueRecord
{
    public int Index { get; set; }
    public string Type { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>One automatic add-on snapshot taken by the automation recorder.</summary>
public sealed class AddonSnapshotRecord
{
    public string Time { get; set; } = "";
    public long Seq { get; set; }
    public string Addon { get; set; } = "";
    public string Reason { get; set; } = "";
    public object? Data { get; set; }
}

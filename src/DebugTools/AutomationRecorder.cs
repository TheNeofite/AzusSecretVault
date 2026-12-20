// Adapted from DalamudDebugTools (Neofite), https://github.com/Neofite/DalamudDebugTools.
// Reviewed local source snapshot: 2026-12-17, assembly version 1.0.0.0.
// The add-on lifecycle listeners are registered while a recording runs instead of for the
// whole plugin lifetime, so an idle diagnostics card has no global listeners attached.
#pragma warning disable CA1031 // One malformed event must not stop the recorder.
#pragma warning disable CA1305 // Timestamp formatting uses fixed, locale-independent patterns.
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.NativeWrapper;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.DebugTools;

/// <summary>
/// Unified read-only automation recorder.
/// Captures (1) all Dalamud add-on lifecycle events while recording, (2) all native
/// ReceiveEvent calls recorded by <see cref="AtkEventTracer"/> and (3) automatic add-on
/// snapshots (AtkValues, node tree, typed views, component/list/numeric input data) at
/// open/refresh/close. A single manually played workflow therefore yields one JSON timeline
/// that can be used to derive the exact native UI calls for automation.
/// </summary>
public sealed unsafe class AutomationRecorder : IDisposable
{
    private const int MaxTimelineEntries = 60000;
    private const int MaxSnapshots = 200;
    private const int SnapshotThrottleMs = 400;
    private const int RefreshTickMs = 100;
    private const int AtkValuesCap = 200;

    private readonly IFramework _framework;
    private readonly IAddonLifecycle _addonLifecycle;
    private readonly ITargetManager _targetManager;
    private readonly AtkEventTracer _tracer;
    private readonly AddonDumper _addonDumper;
    private readonly IPluginLog _log;

    private readonly object _gate = new();
    private readonly List<AutomationLogEntry> _timeline = [];
    private readonly List<AddonSnapshotRecord> _snapshots = [];
    private readonly Dictionary<string, long> _lastSnapshotByAddon = new(StringComparer.Ordinal);
    private readonly AddonEvent[] _registeredEvents =
    [
        AddonEvent.PostSetup, AddonEvent.PreRefresh, AddonEvent.PostRefresh,
        AddonEvent.PreReceiveEvent, AddonEvent.PostReceiveEvent,
        AddonEvent.PreOpen, AddonEvent.PostOpen, AddonEvent.PreClose, AddonEvent.PostClose,
        AddonEvent.PreShow, AddonEvent.PostShow, AddonEvent.PreHide, AddonEvent.PostHide,
        AddonEvent.PreFocus, AddonEvent.PostFocus, AddonEvent.PreFocusChanged, AddonEvent.PostFocusChanged
    ];

    private volatile bool _active;
    private bool _listenersRegistered;
    private bool _disposed;
    private long _seq;
    private int _dropped;
    private long _lastRefreshTick;
    private string _label = "";
    private string _targetContext = "";
    private string _startedAt = "";
    private string _stoppedAt = "";

    public bool Active => _active;
    public int EntryCount { get { lock (_gate) return _timeline.Count; } }
    public int SnapshotCount { get { lock (_gate) return _snapshots.Count; } }
    public int DroppedCount => _dropped;
    public int HookCount => _tracer.HookCount;
    public int KnownListenerCount => _tracer.KnownListenerCount;

    public AutomationRecorder(
        IFramework framework,
        IAddonLifecycle addonLifecycle,
        ITargetManager targetManager,
        AtkEventTracer tracer,
        AddonDumper addonDumper,
        IPluginLog log)
    {
        _framework = framework;
        _addonLifecycle = addonLifecycle;
        _targetManager = targetManager;
        _tracer = tracer;
        _addonDumper = addonDumper;
        _log = log;

        _tracer.Captured += OnCapturedUiEvent;
    }

    private void RegisterListeners()
    {
        if (_listenersRegistered) return;
        _listenersRegistered = true;

        foreach (var evt in _registeredEvents)
        {
            try { _addonLifecycle.RegisterListener(evt, OnAddonLifecycleEvent); }
            catch (Exception ex) { _log.Debug($"[AUTOREC] RegisterListener {evt} failed: {ex.Message}"); }
        }
    }

    private void UnregisterListeners()
    {
        if (!_listenersRegistered) return;
        _listenersRegistered = false;

        foreach (var evt in _registeredEvents)
        {
            try { _addonLifecycle.UnregisterListener(evt, OnAddonLifecycleEvent); }
            catch { }
        }
    }

    public void Start(string label)
    {
        if (_active || _disposed) return;

        lock (_gate)
        {
            _timeline.Clear();
            _snapshots.Clear();
            _lastSnapshotByAddon.Clear();
        }
        _seq = 0;
        _dropped = 0;
        _lastRefreshTick = 0;
        _label = label ?? "";
        _startedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        _stoppedAt = "";
        _targetContext = CaptureTargetContext();

        _active = true;
        RegisterListeners();
        _tracer.Start();
        _framework.Update += OnFrameworkUpdate;

        _log.Information($"[AUTOREC] Recording started. Label='{_label}', Target={_targetContext}");
    }

    public void Stop()
    {
        if (!_active) return;

        _framework.Update -= OnFrameworkUpdate;
        // Capture the final visible UI state before hooks are removed.
        try { SnapshotVisibleAddons("StopVisible"); }
        catch (Exception ex) { _log.Debug($"[AUTOREC] Stop snapshot failed: {ex.Message}"); }

        _active = false;
        _tracer.Stop();
        UnregisterListeners();
        _stoppedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");

        _log.Information($"[AUTOREC] Recording stopped. Entries={EntryCount}, Snapshots={SnapshotCount}, Dropped={_dropped}");
    }

    /// <summary>Manual snapshot of every currently visible add-on (excluding internal "_" HUD units).</summary>
    public void SnapshotVisibleAddons(string reason)
    {
        if (_disposed) return;

        try
        {
            var data = _addonDumper.DumpAllVisibleAddons(new AddonDumpOptions
            {
                IncludeBasicInfo = true,
                IncludeAtkValues = true,
                IncludeNodes = true,
                RecursiveChildren = true,
                MaxValues = 200,
                MaxNodes = 600
            }, maxAddons: 30);

            var record = new AddonSnapshotRecord
            {
                Time = Now(),
                Seq = Interlocked.Increment(ref _seq),
                Addon = "*VisibleAddons*",
                Reason = reason,
                Data = data
            };

            lock (_gate)
            {
                if (_snapshots.Count < MaxSnapshots)
                    _snapshots.Add(record);
            }
            _log.Information($"[AUTOREC] Snapshot '{reason}': {data.Count} addons");
        }
        catch (Exception ex)
        {
            _log.Debug($"[AUTOREC] SnapshotVisibleAddons failed: {ex.Message}");
        }
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        if (!_active || _disposed) return;

        try
        {
            var now = Environment.TickCount64;
            if (now - _lastRefreshTick < RefreshTickMs) return;
            _lastRefreshTick = now;
            _tracer.Refresh();
        }
        catch (Exception ex)
        {
            _log.Debug($"[AUTOREC] Framework refresh failed: {ex.Message}");
        }
    }

    private void OnCapturedUiEvent(UiTraceRecord record)
    {
        if (!_active || _disposed) return;

        try
        {
            var addr = string.IsNullOrEmpty(record.Listener) ? null : record.Listener;
            var entry = new AutomationLogEntry
            {
                Time = Now(),
                Seq = Interlocked.Increment(ref _seq),
                Kind = "UiEvent",
                Event = record.EventType,
                Source = record.ListenerLabel,
                Address = addr,
                EventTypeId = record.EventTypeId,
                EventParam = record.EventParam,
                AtkEvent = record.AtkEvent,
                EventDataHex = record.EventDataHex,
                EventData = record.EventDataView
            };
            Append(entry);
        }
        catch (Exception ex)
        {
            _log.Debug($"[AUTOREC] UiEvent append failed: {ex.Message}");
        }
    }

    private void OnAddonLifecycleEvent(AddonEvent eventType, AddonArgs args)
    {
        if (!_active || _disposed) return;

        try
        {
            var name = args.AddonName ?? "";
            var address = args.Addon.Address;
            if (address == IntPtr.Zero && string.IsNullOrEmpty(name)) return;

            var entry = new AutomationLogEntry
            {
                Time = Now(),
                Seq = Interlocked.Increment(ref _seq),
                Kind = "AddonEvent",
                Event = eventType.ToString(),
                Source = name,
                Address = address != IntPtr.Zero ? "0x" + address.ToInt64().ToString("X") : null
            };

            try
            {
                entry.Visible = args.Addon.IsVisible;
                entry.Ready = args.Addon.IsReady;
            }
            catch { }

            switch (args)
            {
                case AddonReceiveEventArgs recv:
                    try
                    {
                        var et = recv.AtkEventType;
                        entry.AtkEventType = et.ToString();
                        entry.EventTypeId = (int)et;
                        entry.EventParam = recv.EventParam;
                    }
                    catch { }
                    entry.AtkEvent = EventDataFormatter.DescribeAtkEvent((AtkEvent*)recv.AtkEvent);
                    {
                        var (hex, view) = EventDataFormatter.DescribeAtkEventData((AtkEventData*)recv.AtkEventData);
                        entry.EventDataHex = hex;
                        entry.EventData = view;
                    }
                    break;

                case AddonRefreshArgs refresh:
                    entry.Extra = new Dictionary<string, object?> { ["AtkValueCount"] = refresh.AtkValueCount };
                    break;

                case AddonSetupArgs setup:
                    entry.Extra = new Dictionary<string, object?> { ["AtkValueCount"] = setup.AtkValueCount };
                    break;

                case AddonCloseArgs close:
                    entry.Extra = new Dictionary<string, object?> { ["FireCallback"] = close.FireCallback };
                    break;

                case AddonShowArgs show:
                    entry.Extra = new Dictionary<string, object?>
                    {
                        ["SilenceOpenSoundEffect"] = show.SilenceOpenSoundEffect,
                        ["UnsetShowHideFlags"] = show.UnsetShowHideFlags
                    };
                    break;

                case AddonHideArgs hide:
                    entry.Extra = new Dictionary<string, object?>
                    {
                        ["CallHideCallback"] = hide.CallHideCallback,
                        ["SetShowHideFlags"] = hide.SetShowHideFlags
                    };
                    break;

                case AddonFocusChangedArgs focus:
                    entry.Extra = new Dictionary<string, object?> { ["ShouldFocus"] = focus.ShouldFocus };
                    break;
            }

            if (address != IntPtr.Zero && string.IsNullOrEmpty(entry.AtkEventType))
            {
                try { entry.AtkValues = AddonDumper.ReadAtkValues(args.Addon, AtkValuesCap); }
                catch { }
            }

            if (!string.IsNullOrEmpty(name) && entry.AtkEventType == null)
                entry.Extra ??= new Dictionary<string, object?>();

            Append(entry);

            if (address == IntPtr.Zero) return;

            switch (eventType)
            {
                case AddonEvent.PostOpen:
                    _tracer.RefreshAddon(address);
                    TakeAddonSnapshot(name, args.Addon, "PostOpen", force: true);
                    break;

                case AddonEvent.PostSetup:
                    _tracer.RefreshAddon(address);
                    TakeAddonSnapshot(name, args.Addon, "PostSetup", force: true);
                    break;

                case AddonEvent.PostShow:
                    _tracer.RefreshAddon(address);
                    TakeAddonSnapshot(name, args.Addon, eventType.ToString(), force: false);
                    break;

                case AddonEvent.PostRefresh:
                    _tracer.RefreshAddon(address);
                    TakeAddonSnapshot(name, args.Addon, "PostRefresh", force: false);
                    break;

                case AddonEvent.PreClose:
                    TakeAddonSnapshot(name, args.Addon, "PreClose", force: true);
                    break;

                case AddonEvent.PreOpen:
                case AddonEvent.PostClose:
                    _tracer.Refresh();
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"[AUTOREC] Lifecycle handler ({eventType}) failed: {ex.Message}");
        }
    }

    private void TakeAddonSnapshot(string name, AtkUnitBasePtr addon, string reason, bool force)
    {
        if (string.IsNullOrEmpty(name) || addon.IsNull) return;

        var now = Environment.TickCount64;
        if (!force)
        {
            if (_lastSnapshotByAddon.TryGetValue(name, out var last) && now - last < SnapshotThrottleMs)
                return;
            _lastSnapshotByAddon[name] = now;
        }

        lock (_gate)
        {
            if (_snapshots.Count >= MaxSnapshots) return;
        }

        try
        {
            var dump = _addonDumper.DumpAddon(name, addon, new AddonDumpOptions
            {
                IncludeBasicInfo = true,
                IncludeAtkValues = true,
                IncludeNodes = true,
                RecursiveChildren = true,
                MaxValues = 200,
                MaxNodes = 1200
            });

            object? data;
            try { data = JToken.Parse(dump.Json); }
            catch { data = dump.Json; }

            var record = new AddonSnapshotRecord
            {
                Time = Now(),
                Seq = Interlocked.Increment(ref _seq),
                Addon = name,
                Reason = reason,
                Data = data
            };

            lock (_gate)
            {
                if (_snapshots.Count < MaxSnapshots)
                    _snapshots.Add(record);
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"[AUTOREC] Snapshot {name}/{reason} failed: {ex.Message}");
        }
    }

    private void Append(AutomationLogEntry entry)
    {
        lock (_gate)
        {
            if (_timeline.Count < MaxTimelineEntries)
                _timeline.Add(entry);
            else
                _dropped++;
        }
    }

    private string CaptureTargetContext()
    {
        try
        {
            var target = _targetManager.Target;
            if (target == null) return "No target";
            return $"{target.Name.TextValue} | Kind={target.ObjectKind} | EntityId={target.EntityId}";
        }
        catch (Exception ex)
        {
            return $"Target unavailable: {ex.Message}";
        }
    }

    private static string Now() => DateTime.Now.ToString("HH:mm:ss.fff");

    public string BuildJson()
    {
        List<AutomationLogEntry> timeline;
        List<AddonSnapshotRecord> snapshots;
        lock (_gate)
        {
            timeline = [.. _timeline];
            snapshots = [.. _snapshots];
        }

        var output = new
        {
            Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Label = _label,
            StartedAt = _startedAt,
            StoppedAt = _stoppedAt,
            Active = _active,
            Target = _targetContext,
            TimelineCount = timeline.Count,
            SnapshotCount = snapshots.Count,
            DroppedEvents = _dropped,
            HookCount = _tracer.HookCount,
            KnownListenerCount = _tracer.KnownListenerCount,
            HookedFunctions = _tracer.GetHookedFunctions(),
            KnownListeners = _tracer.GetKnownListeners(),
            Snapshots = snapshots,
            Timeline = timeline
        };

        return JsonConvert.SerializeObject(output, Formatting.Indented);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _active = false;

        try { _framework.Update -= OnFrameworkUpdate; }
        catch { }

        UnregisterListeners();

        _tracer.Captured -= OnCapturedUiEvent;
        _tracer.Dispose();
    }
}

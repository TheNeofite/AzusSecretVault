// Adapted from DalamudDebugTools (Neofite), https://github.com/Neofite/DalamudDebugTools.
// Reviewed local source snapshot: 2026-12-17, assembly version 1.0.0.0.
// Module range discovery was moved from the constructor to Start so the tracer only pays
// that cost while a recording is actually running.
#pragma warning disable CA1003 // The tracer uses a plain Action<T> event for its lightweight observer.
#pragma warning disable CA1031 // Read-only tracing must never break the game's event dispatch.
#pragma warning disable CA1305 // Pointer and hex formatting is locale independent.
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace AzusSecretVault.DebugTools;

/// <summary>
/// Read-only observer for native Atk listener events.
/// It installs a detour on the ReceiveEvent function (vtable index 2) of all loaded add-ons,
/// their known embedded listeners (popup menus, retainer sell buttons/inputs, ...) and all
/// component nodes found in their node trees. Recorded events are always forwarded to the
/// original function; this class never creates or dispatches a game UI event.
/// </summary>
public sealed unsafe class AtkEventTracer : IDisposable
{
    // AtkEventListener.ReceiveEvent is virtual function index 2 with the signature
    //   void (AtkEventListener* this, AtkEventType eventType, int eventParam,
    //         AtkEvent* atkEvent, AtkEventData* atkEventData)
    // AtkUnitBase / AtkComponentBase / PopupMenu / PopupMenuDerive embed AtkEventListener at 0x0.
    private const int ReceiveEventVtableIndex = 2;
    private const int MaxEvents = 40000;
    private const int TreeScanThrottleMs = 500;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ReceiveEventDelegate(
        AtkEventListener* listener,
        AtkEventType eventType,
        int eventParam,
        AtkEvent* atkEvent,
        AtkEventData* atkEventData);

    private readonly IGameInteropProvider _interop;
    private readonly IPluginLog _log;

    private readonly object _hookGate = new();
    private readonly List<Hook<ReceiveEventDelegate>> _hooks = [];
    private readonly ConcurrentDictionary<IntPtr, string> _hookedFunctions = new();
    private readonly ConcurrentDictionary<IntPtr, string> _labels = new();
    private readonly ConcurrentDictionary<IntPtr, long> _lastTreeScan = new();
    private readonly ConcurrentQueue<UiTraceRecord> _events = new();
    private readonly List<(IntPtr Start, IntPtr End)> _moduleRanges = [];

    private bool _active;
    private DateTime? _startedAt;
    private int _dropped;
    private bool _disposed;

    /// <summary>Raised after a ReceiveEvent was observed (the original is called regardless).</summary>
    public event Action<UiTraceRecord>? Captured;

    public bool Active => _active;
    public int EventCount => _events.Count;

    public int HookCount
    {
        get
        {
            lock (_hookGate) return _hooks.Count;
        }
    }

    public int KnownListenerCount => _labels.Count;

    public AtkEventTracer(IGameInteropProvider interop, IPluginLog log)
    {
        _interop = interop;
        _log = log;
    }

    private void LoadModuleRanges()
    {
        if (_moduleRanges.Count > 0) return;

        try
        {
            using var proc = Process.GetCurrentProcess();
            foreach (ProcessModule m in proc.Modules)
            {
                if (m.BaseAddress == IntPtr.Zero) continue;
                _moduleRanges.Add((m.BaseAddress, IntPtr.Add(m.BaseAddress, m.ModuleMemorySize)));
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"[TRACE] Module enumeration failed: {ex.Message}");
        }
    }

    public void Start()
    {
        if (_active || _disposed) return;

        LoadModuleRanges();
        while (_events.TryDequeue(out _)) { }
        _dropped = 0;
        _labels.Clear();
        _lastTreeScan.Clear();
        _hookedFunctions.Clear();
        _startedAt = DateTime.Now;
        _active = true;

        RefreshInternal(forceTreeScan: true);

        _log.Information($"[TRACE] UI event trace started. Hooks installed: {HookCount}, listeners: {_labels.Count}");
    }

    public void Stop()
    {
        if (!_active) return;
        _active = false;
        RemoveHooks();
        _log.Information($"[TRACE] UI event trace stopped. Captured events: {_events.Count}");
    }

    public void Clear()
    {
        while (_events.TryDequeue(out _)) { }
        _dropped = 0;
    }

    /// <summary>
    /// Must be called from the main/framework thread. Discovers all currently loaded add-ons
    /// via RaptureAtkUnitManager.AllLoadedUnitsList and installs missing hooks.
    /// </summary>
    public void Refresh()
    {
        if (!_active || _disposed) return;
        RefreshInternal(forceTreeScan: false);
    }

    /// <summary>
    /// Must be called from the main/framework thread. Re-scans one specific add-on immediately
    /// (used when an add-on opens/refreshes/shows so freshly built nodes are hooked right away).
    /// </summary>
    public void RefreshAddon(IntPtr addonAddress)
    {
        if (!_active || _disposed || addonAddress == IntPtr.Zero) return;
        try
        {
            var addon = (AtkUnitBase*)addonAddress;
            var name = addon->NameString;
            if (string.IsNullOrEmpty(name))
                name = $"Addon#{addon->Id}";
            RegisterAddon(addon, name, forceTreeScan: true);
        }
        catch (Exception ex)
        {
            _log.Debug($"[TRACE] RefreshAddon(0x{addonAddress.ToInt64():X}) failed: {ex.Message}");
        }
    }

    private void RefreshInternal(bool forceTreeScan)
    {
        if (!_active || _disposed) return;
        try
        {
            var mgr = RaptureAtkUnitManager.Instance();
            if (mgr == null) return;

            var list = &mgr->AllLoadedUnitsList;
            var entries = list->Entries;
            if (entries.Length == 0) return;

            var count = Math.Min((int)list->Count, entries.Length);
            for (var i = 0; i < count; i++)
            {
                try
                {
                    var addon = entries[i].Value;
                    if (addon == null) continue;

                    string? name;
                    try { name = addon->NameString; }
                    catch { name = null; }
                    if (string.IsNullOrEmpty(name))
                        name = $"Addon#{addon->Id}";

                    RegisterAddon(addon, name, forceTreeScan);
                }
                catch (Exception ex)
                {
                    _log.Debug($"[TRACE] Register addon #{i} failed: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"[TRACE] Refresh failed: {ex.Message}");
        }
    }

    private void RegisterAddon(AtkUnitBase* addon, string name, bool forceTreeScan)
    {
        RegisterAndHook((AtkEventListener*)addon, name);

        if (name == "SelectString")
        {
            var selectString = (AddonSelectString*)addon;
            HookPopup(name, (PopupMenu*)&selectString->PopupMenu);
        }
        else if (name == "SelectIconString")
        {
            var selectIconString = (AddonSelectIconString*)addon;
            HookPopup(name, (PopupMenu*)&selectIconString->PopupMenu);
        }
        else if (name == "RetainerSell")
        {
            var rs = (AddonRetainerSell*)addon;
            RegisterAndHook((AtkEventListener*)rs->Confirm, "RetainerSell.Confirm");
            RegisterAndHook((AtkEventListener*)rs->Cancel, "RetainerSell.Cancel");
            RegisterAndHook((AtkEventListener*)rs->ComparePrices, "RetainerSell.ComparePrices");
            RegisterAndHook((AtkEventListener*)rs->AskingPrice, "RetainerSell.AskingPrice");
            RegisterAndHook((AtkEventListener*)rs->Quantity, "RetainerSell.Quantity");
        }
        else if (name == "InputNumeric")
        {
            var input = (AddonInputNumeric*)addon;
            RegisterAndHook((AtkEventListener*)input->OkButton, "InputNumeric.OkButton");
            RegisterAndHook((AtkEventListener*)input->CancelButton, "InputNumeric.CancelButton");
            RegisterAndHook((AtkEventListener*)input->NumericInput, "InputNumeric.NumericInput");
        }
        else if (name == "CutSceneSelectString")
        {
            var cutscene = (AddonCutSceneSelectString*)addon;
            RegisterAndHook((AtkEventListener*)cutscene->OptionList, "CutSceneSelectString.OptionList");
        }
        else if (name == "Shop")
        {
            var shop = (AddonShop*)addon;
            RegisterAndHook((AtkEventListener*)shop->BuyList, "Shop.BuyList");
            RegisterAndHook((AtkEventListener*)shop->BuybackList, "Shop.BuybackList");
        }

        // Throttled component-tree scan for visible add-ons (forced when explicitly requested).
        var key = (IntPtr)addon;
        var now = Environment.TickCount64;
        var due = forceTreeScan ||
                  !_lastTreeScan.TryGetValue(key, out var last) ||
                  now - last >= TreeScanThrottleMs;
        if (!due) return;

        _lastTreeScan[key] = now;
        try
        {
            HookComponentTree(&addon->UldManager, name, 0, []);
        }
        catch (Exception ex)
        {
            _log.Debug($"[TRACE] Component tree scan for {name} failed: {ex.Message}");
        }
    }

    private void HookPopup(string addonName, PopupMenu* popup)
    {
        if (popup == null) return;
        RegisterAndHook((AtkEventListener*)popup, $"{addonName}.PopupMenu");

        var list = popup->List;
        if (list == null) return;
        RegisterAndHook((AtkEventListener*)list, $"{addonName}.PopupMenu.List");

        try
        {
            HookComponentTree(&list->UldManager, $"{addonName}.PopupMenu.List", 0, []);
        }
        catch (Exception ex)
        {
            _log.Debug($"[TRACE] Popup list tree scan for {addonName} failed: {ex.Message}");
        }
    }

    private void HookComponentTree(AtkUldManager* uld, string prefix, int depth, HashSet<IntPtr> visited)
    {
        if (uld == null || depth > 2 || uld->NodeList == null) return;

        var count = Math.Min((int)uld->NodeListCount, 2000);
        for (var i = 0; i < count; i++)
        {
            var node = uld->NodeList[i];
            if (node == null) continue;

            AtkComponentBase* component;
            try
            {
                // The game's own component resolver handles the actual runtime node types.
                component = node->GetComponent();
            }
            catch
            {
                component = null;
            }
            if (component == null) continue;

            var key = (IntPtr)component;
            if (!visited.Add(key)) continue;

            var componentType = ComponentType.Base;
            try { componentType = component->GetComponentType(); }
            catch { }

            var label = $"{prefix}.Node[{node->NodeId}].{componentType}";
            RegisterAndHook((AtkEventListener*)component, label);

            try
            {
                HookComponentTree(&component->UldManager, label, depth + 1, visited);
            }
            catch
            {
                // Ignore unreadable sub components.
            }
        }
    }

    private void RegisterAndHook(AtkEventListener* listener, string label)
    {
        if (listener == null) return;

        var key = (IntPtr)listener;

        // Special labels (e.g. "RetainerSell.Confirm") must not be overwritten by generic node labels.
        if (label.Contains(".Node[", StringComparison.Ordinal) &&
            _labels.TryGetValue(key, out var existing) &&
            !string.IsNullOrEmpty(existing) &&
            !existing.Contains(".Node[", StringComparison.Ordinal))
        {
            // Keep the existing special label.
        }
        else
        {
            _labels[key] = label;
        }

        void** vtable;
        try { vtable = (void**)listener->VirtualTable; }
        catch { return; }
        if (vtable == null) return;

        var function = vtable[ReceiveEventVtableIndex];
        if (function == null) return;

        EnsureHook((IntPtr)function, label);
    }

    private void EnsureHook(IntPtr address, string label)
    {
        if (address == IntPtr.Zero || _hookedFunctions.ContainsKey(address)) return;

        if (_moduleRanges.Count > 0 && !IsInsideModule(address))
        {
            _log.Debug($"[TRACE] Skipping function outside loaded modules: 0x{address:X} ({label})");
            return;
        }

        Hook<ReceiveEventDelegate>? hook = null;
        ReceiveEventDelegate detour = (listener, eventType, eventParam, atkEvent, atkEventData) =>
        {
            try
            {
                Capture(listener, eventType, eventParam, atkEvent, atkEventData);
            }
            catch
            {
                // Ignore capture failures.
            }

            var original = hook?.Original;
            if (original != null)
                original(listener, eventType, eventParam, atkEvent, atkEventData);
        };

        hook = _interop.HookFromAddress(address, detour);

        _hookedFunctions[address] = label;
        lock (_hookGate)
        {
            _hooks.Add(hook);
        }
        hook.Enable();

        _log.Debug($"[TRACE] Hooked ReceiveEvent 0x{address:X} ({label})");
    }

    private bool IsInsideModule(IntPtr address)
    {
        foreach (var (start, end) in _moduleRanges)
        {
            if (address.ToInt64() >= start.ToInt64() && address.ToInt64() < end.ToInt64())
                return true;
        }
        return false;
    }

    private void RemoveHooks()
    {
        List<Hook<ReceiveEventDelegate>> hooks;
        lock (_hookGate)
        {
            hooks = _hooks.ToList();
            _hooks.Clear();
        }

        foreach (var hook in hooks)
        {
            try
            {
                hook.Disable();
                hook.Dispose();
            }
            catch (Exception ex)
            {
                _log.Debug($"[TRACE] Hook dispose failed: {ex.Message}");
            }
        }

        // Keep _hookedFunctions/_labels as report data until the next Start()/Dispose().
    }

    private void Capture(
        AtkEventListener* listener,
        AtkEventType eventType,
        int eventParam,
        AtkEvent* atkEvent,
        AtkEventData* atkEventData)
    {
        if (!_active) return;

        var key = (IntPtr)listener;
        if (!_labels.TryGetValue(key, out var label) || string.IsNullOrEmpty(label)) return;

        var record = new UiTraceRecord
        {
            Time = DateTime.Now.ToString("HH:mm:ss.fff"),
            Listener = "0x" + key.ToInt64().ToString("X"),
            ListenerLabel = label,
            EventType = eventType.ToString(),
            EventTypeId = (int)eventType,
            EventParam = eventParam,
            AtkEvent = EventDataFormatter.DescribeAtkEvent(atkEvent)
        };

        var (hex, view) = EventDataFormatter.DescribeAtkEventData(atkEventData);
        record.EventDataHex = hex;
        record.EventDataView = view;

        if (_events.Count < MaxEvents)
        {
            _events.Enqueue(record);
        }
        else
        {
            Interlocked.Increment(ref _dropped);
        }

        try
        {
            Captured?.Invoke(record);
        }
        catch
        {
            // Ignore observer failures.
        }
    }

    public object[] GetHookedFunctions()
    {
        return _hookedFunctions
            .Select(kv => new { Address = "0x" + kv.Key.ToInt64().ToString("X"), Owner = kv.Value })
            .ToArray();
    }

    public object[] GetKnownListeners()
    {
        return _labels
            .Select(kv => new { Address = "0x" + kv.Key.ToInt64().ToString("X"), Label = kv.Value })
            .OrderBy(x => x.Label, StringComparer.Ordinal)
            .ToArray();
    }

    public string BuildJson()
    {
        var events = _events.ToArray();

        var output = new
        {
            Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            StartedAt = _startedAt?.ToString("yyyy-MM-dd HH:mm:ss"),
            Active = _active,
            EventCount = events.Length,
            Dropped = _dropped,
            HookedFunctions = GetHookedFunctions(),
            KnownListeners = GetKnownListeners(),
            Events = events
        };

        return JsonConvert.SerializeObject(output, Formatting.Indented);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _active = false;
        RemoveHooks();
        _hookedFunctions.Clear();
        _labels.Clear();
        _lastTreeScan.Clear();
        while (_events.TryDequeue(out _)) { }
    }
}

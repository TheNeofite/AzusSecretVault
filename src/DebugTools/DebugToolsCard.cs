// Adapted from DalamudDebugTools (Neofite), https://github.com/Neofite/DalamudDebugTools.
// Reviewed local source snapshot: 2026-12-17, assembly version 1.0.0.0.
// The original DebugWindow is embedded as a card on the vault's Diagnostics page. The
// separate /ddt command and window are not ported; everything runs inside the vault window.
#pragma warning disable CA1031 // Debug UI actions report failures inline and must never escape.
#pragma warning disable CA1305 // Timestamp formatting uses fixed, locale-independent patterns.
using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;

namespace AzusSecretVault.DebugTools;

/// <summary>
/// Diagnostics card with the DalamudDebugTools feature set: add-on dumps, a read-only
/// native UI event trace, an automation recorder and a quick dump of the current UI state.
/// </summary>
public static class DebugToolsCard
{
    private const string DumpFolderName = "DebugDumps";
    private const int MaxResultLength = 500000;

    // Known add-on names for the quick dump.
    private static readonly string[] WatchAddons =
    [
        "SelectString", "SelectIconString", "MerchantEquipSelect", "RetainerSell",
        "InputNumeric", "Shop", "CutSceneSelectString", "ItemList",
        "Mannequin", "HousingMannequin", "DisplayMannequin", "CharaCard",
        "InputNumber", "ShopExchangeCurrency", "NumberInput",
        "ContextMenu", "Inventory", "ItemSearch", "ItemDetail"
    ];

    private static AddonDumper? _addonDumper;
    private static AtkEventTracer? _tracer;
    private static AutomationRecorder? _recorder;
    private static DebugDumpExporter? _exporter;

    private static string _recordLabel = "";
    private static string _recordStatus = "";
    private static string _lastResult = "";

    // Quick dump checkboxes.
    private static bool _includeAddonNames = true;
    private static bool _includeAddonValues = true;
    private static bool _includeTarget = true;
    private static bool _includeInventory = true;

    /// <summary>Creates the debug services on first use.</summary>
    private static void EnsureInitialized()
    {
        if (_recorder is not null) return;

        var log = Plugin.PluginLog;
        var dumpDirectory = Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), DumpFolderName);
        _exporter = new DebugDumpExporter(log, dumpDirectory);
        _addonDumper = new AddonDumper(Plugin.GameGui, log);
        _tracer = new AtkEventTracer(Plugin.GameInteropProvider, log);
        _recorder = new AutomationRecorder(
            Plugin.Framework,
            Plugin.AddonLifecycle,
            Plugin.TargetManager,
            _tracer,
            _addonDumper,
            log);
    }

    /// <summary>Stops a running recording and releases every hook and listener.</summary>
    public static void Dispose()
    {
        try { _recorder?.Stop(); }
        catch (Exception) { }
        _recorder?.Dispose();
        _tracer?.Dispose();
        _recorder = null;
        _tracer = null;
        _addonDumper = null;
        _exporter = null;
    }

    public static void Draw()
    {
        EnsureInitialized();
        if (_recorder is null || _addonDumper is null || _exporter is null)
        {
            ImGui.TextDisabled("The debug tools are not available.");
            return;
        }

        ImGui.TextWrapped(
            "Read-only debug helpers: dump the current add-on state, trace native UI events and record a "
            + "manually played workflow into one JSON timeline. Dumps are written to the vault's "
            + "DebugDumps folder.");
        ImGui.Spacing();

        DrawRecorder(_recorder);
        ImGui.Separator();
        DrawQuickDump();
        ImGui.Separator();
        DrawResult();
    }

    private static void DrawRecorder(AutomationRecorder recorder)
    {
        Widgets.SectionHeader(FontAwesomeIcon.Circle, "Automation recorder");

        ImGui.SetNextItemWidth(320f);
        ImGui.InputText("Label##debugRecordLabel", ref _recordLabel, 128);

        if (!recorder.Active)
        {
            if (ImGui.Button("REC START (full workflow)", new Vector2(220f, 30f)))
            {
                recorder.Start(_recordLabel);
                _recordStatus = "Recording. Play the workflow completely by hand now.";
            }
        }
        else
        {
            if (ImGui.Button("REC STOP", new Vector2(220f, 30f)))
            {
                recorder.Stop();
                _recordStatus =
                    $"Recording stopped: {recorder.EntryCount} timeline entries, "
                    + $"{recorder.SnapshotCount} snapshots captured. Use 'Save log' now.";
            }
            ImGui.SameLine();
            ImGui.TextColored(
                new Vector4(0.3f, 1f, 0.3f, 1f),
                $"REC ({recorder.EntryCount} events, {recorder.SnapshotCount} snapshots)");
        }

        if (ImGui.Button("Save log##debugSaveLog", new Vector2(150f, 24f)))
        {
            try
            {
                var path = _exporter!.Save(recorder.BuildJson(), "AutomationLog");
                _recordStatus = $"Automation log saved: {path}";
            }
            catch (Exception ex)
            {
                _recordStatus = $"Saving failed: {ex.Message}";
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Snapshot now (visible add-ons)##debugSnapshot", new Vector2(240f, 24f)))
        {
            try
            {
                recorder.SnapshotVisibleAddons("Manual");
                _recordStatus = $"Snapshot saved ({recorder.SnapshotCount} snapshots, {recorder.EntryCount} events).";
            }
            catch (Exception ex)
            {
                _recordStatus = $"Snapshot failed: {ex.Message}";
            }
        }

        using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
        {
            ImGui.TextWrapped(
                "Click through the workflow once by hand: mannequin -> 'Select gear to sell' -> slot -> item -> "
                + "price -> confirm. Hooks, listeners and snapshots are written into ONE AutomationLog JSON.");
        }

        ImGui.Text(
            $"Status: Hooks={recorder.HookCount}, Listeners={recorder.KnownListenerCount}, "
            + $"Timeline={recorder.EntryCount}, Snapshots={recorder.SnapshotCount}, Dropped={recorder.DroppedCount}");

        if (!string.IsNullOrEmpty(_recordStatus))
            ImGui.TextWrapped(_recordStatus);
    }

    private static void DrawQuickDump()
    {
        Widgets.SectionHeader(FontAwesomeIcon.Bug, "Quick dump");

        ImGui.Checkbox("Add-on names##debugQdNames", ref _includeAddonNames);
        ImGui.SameLine();
        ImGui.Checkbox("Add-on data##debugQdValues", ref _includeAddonValues);
        ImGui.SameLine();
        ImGui.Checkbox("Target##debugQdTarget", ref _includeTarget);
        ImGui.SameLine();
        ImGui.Checkbox("Inventory##debugQdInventory", ref _includeInventory);

        if (ImGui.Button("Quick dump##debugQdRun", new Vector2(150f, 26f)))
            QuickDump();

        ImGui.SameLine();
        if (ImGui.Button("Open DebugDumps##debugQdOpen", new Vector2(160f, 26f)))
        {
            try
            {
                using var process = Process.Start("explorer.exe", _exporter!.ExportDirectory);
            }
            catch (Exception)
            {
                // Opening the folder is best effort.
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Add-on snapshot##debugAddonSnapshot", new Vector2(-1f, 26f)))
            DumpUiAddons();
    }

    private static void DrawResult()
    {
        if (string.IsNullOrEmpty(_lastResult))
            return;

        Widgets.SectionHeader(FontAwesomeIcon.FileAlt, "Result");
        ImGui.InputTextMultiline(
            "##debugResult",
            ref _lastResult,
            MaxResultLength,
            new Vector2(-1f, 220f),
            ImGuiInputTextFlags.ReadOnly);

        if (ImGui.Button("Save result##debugSaveResult"))
        {
            try
            {
                var path = _exporter!.Save(_lastResult, "DebugDump");
                _lastResult += $"\n\nSaved: {path}";
            }
            catch (Exception ex)
            {
                _lastResult += $"\n\nSaving failed: {ex.Message}";
            }
        }
    }

    private static void QuickDump()
    {
        var output = new Dictionary<string, object?>
        {
            ["Timestamp"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        };

        try
        {
            if (_includeAddonNames || _includeAddonValues)
            {
                var addonData = new Dictionary<string, object?>();
                foreach (var name in WatchAddons)
                {
                    try
                    {
                        var addon = Plugin.GameGui.GetAddonByName(name, 1);
                        if (addon.IsNull) continue;

                        var info = new Dictionary<string, object?> { ["Found"] = true, ["IsVisible"] = addon.IsVisible };

                        if (_includeAddonValues)
                            info["AtkValues"] = AddonDumper.ReadAtkValues(addon, 100);

                        addonData[name] = info;
                    }
                    catch (Exception)
                    {
                        // One unreadable add-on must not abort the dump.
                    }
                }
                output["Addons"] = addonData;
            }

            if (_includeTarget)
            {
                var target = Plugin.TargetManager.Target;
                output["Target"] = target != null
                    ? new
                    {
                        Name = target.Name.TextValue,
                        Kind = target.ObjectKind.ToString(),
                        EntityId = target.EntityId
                    }
                    : (object)"No target";
            }

            if (_includeInventory)
            {
                var invData = new List<object>();
                foreach (var type in Enum.GetValues<Dalamud.Game.Inventory.GameInventoryType>())
                {
                    try
                    {
                        var items = Plugin.GameInventory.GetInventoryItems(type);
                        foreach (var item in items)
                        {
                            if (item.IsEmpty) continue;
                            invData.Add(new
                            {
                                Container = type.ToString(),
                                ItemId = item.ItemId,
                                Quantity = item.Quantity,
                                HQ = item.IsHq
                            });
                        }
                    }
                    catch (Exception)
                    {
                        // A container that is not loaded is skipped.
                    }
                }
                output["Inventory"] = invData;
            }

            _lastResult = JsonConvert.SerializeObject(output, Formatting.Indented);
            Plugin.PluginLog.Information("Quick dump complete");
        }
        catch (Exception ex)
        {
            _lastResult = $"Error: {ex.Message}";
            Plugin.PluginLog.Error(ex, "Quick dump failed");
        }
    }

    private static void DumpUiAddons()
    {
        if (_addonDumper is null)
            return;

        var output = new Dictionary<string, object?>
        {
            ["Timestamp"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        };

        foreach (var name in new[]
                 {
                     "SelectString", "SelectIconString", "MerchantEquipSelect", "RetainerSell",
                     "InputNumeric", "CutSceneSelectString", "Shop"
                 })
        {
            try
            {
                var result = _addonDumper.DumpAddonByName(name, new AddonDumpOptions
                {
                    IncludeBasicInfo = true,
                    IncludeAtkValues = true,
                    IncludeNodes = true,
                    MaxValues = 200,
                    MaxNodes = 2000
                });
                output[name] = JsonConvert.DeserializeObject(result.Json);
            }
            catch (Exception ex)
            {
                output[name] = new { Error = ex.Message };
            }
        }

        _lastResult = JsonConvert.SerializeObject(output, Formatting.Indented);
        Plugin.PluginLog.Information("UI addon snapshot complete");
    }
}

// Adapted from DalamudDebugTools (Neofite), https://github.com/Neofite/DalamudDebugTools.
// Reviewed local source snapshot: 2026-12-17, assembly version 1.0.0.0.
#pragma warning disable CA1031 // A read-only debug dump must never break the game or the UI.
#pragma warning disable CA1305 // Pointer and hex formatting is locale independent.
using Dalamud.Game.NativeWrapper;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.DebugTools;

/// <summary>
/// Read-only add-on snapshot. Uses verified FFXIVClientStructs layouts to dump
/// AtkValues, the real AtkResNode tree, component pointers/data, registered AtkEvents
/// and the embedded PopupMenu data of SelectString/SelectIconString.
/// </summary>
public sealed unsafe class AddonDumper
{
    private readonly IGameGui _gameGui;
    private readonly IPluginLog _log;

    public AddonDumper(IGameGui gameGui, IPluginLog log)
    {
        _gameGui = gameGui;
        _log = log;
    }

    public DumpResult DumpAddonByName(string name, AddonDumpOptions opts)
    {
        ArgumentNullException.ThrowIfNull(opts);
        try
        {
            var addonPtr = _gameGui.GetAddonByName(name, 1);
            if (addonPtr.IsNull)
                return new DumpResult("Addon", name, DateTime.Now, "{}", new() { ["Error"] = "Addon not found" });

            return DumpAddon(name, addonPtr, opts);
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Failed to dump addon {name}");
            return new DumpResult("Addon", name, DateTime.Now, "{}", new() { ["Error"] = ex.Message });
        }
    }

    /// <summary>
    /// Dumps an add-on from a known AtkUnitBasePtr (for example from AddonLifecycle event args).
    /// </summary>
    public DumpResult DumpAddon(string name, AtkUnitBasePtr addonPtr, AddonDumpOptions opts)
    {
        ArgumentNullException.ThrowIfNull(opts);
        try
        {
            if (addonPtr.Address == IntPtr.Zero)
                return new DumpResult("Addon", name, DateTime.Now, "{}", new() { ["Error"] = "Addon pointer is null" });

            var addon = (AtkUnitBase*)addonPtr.Address;
            if (addon == null)
                return new DumpResult("Addon", name, DateTime.Now, "{}", new() { ["Error"] = "Addon pointer is null" });

            var summary = new Dictionary<string, object?>();
            var jsonObj = new Dictionary<string, object?>();

            if (opts.IncludeBasicInfo)
            {
                jsonObj["Name"] = name;
                jsonObj["Address"] = "0x" + ((ulong)addon).ToString("X");
                jsonObj["Id"] = addon->Id;
                jsonObj["ParentId"] = addon->ParentId;
                jsonObj["HostId"] = addon->HostId;
                jsonObj["IsReady"] = addon->IsReady;
                jsonObj["IsVisible"] = addon->IsVisible;
                jsonObj["DepthLayer"] = addon->DepthLayer;
                jsonObj["X"] = addon->X;
                jsonObj["Y"] = addon->Y;
                jsonObj["AtkValuesCount"] = addon->AtkValuesCount;
                summary["Name"] = name;
                summary["Visible"] = addon->IsVisible;
            }

            if (opts.IncludeAtkValues)
            {
                var values = ReadAtkValues(addonPtr, opts.MaxValues);
                jsonObj["AtkValues"] = values;
                summary["ValueCount"] = values.Count;
            }

            // Add-on specific typed views (verified FFXIVClientStructs layouts).
            try
            {
                if (name == "SelectString")
                    jsonObj["SelectString"] = DumpSelectString(addon);
                else if (name == "SelectIconString")
                    jsonObj["SelectIconString"] = DumpSelectIconString(addon);
                else if (name == "RetainerSell")
                    jsonObj["RetainerSell"] = DumpRetainerSell(addon);
                else if (name == "InputNumeric")
                    jsonObj["InputNumeric"] = DumpInputNumeric(addon);
                else if (name == "CutSceneSelectString")
                    jsonObj["CutSceneSelectString"] = DumpCutSceneSelectString(addon);
                else if (name == "Shop")
                    jsonObj["Shop"] = DumpShop(addon);
            }
            catch (Exception ex)
            {
                jsonObj["TypedViewError"] = ex.Message;
            }

            var nodeCount = 0;
            if (opts.IncludeNodes)
            {
                var nodes = DumpNodes(addon, opts.MaxNodes, ref nodeCount);
                jsonObj["Nodes"] = nodes;
                summary["NodeCount"] = nodeCount;
            }

            var json = JsonConvert.SerializeObject(jsonObj, Formatting.Indented);
            return new DumpResult("Addon", name, DateTime.Now, json, summary);
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Failed to dump addon {name}");
            return new DumpResult("Addon", name, DateTime.Now, "{}", new() { ["Error"] = ex.Message });
        }
    }

    /// <summary>
    /// Dumps every currently visible, named add-on from RaptureAtkUnitManager.AllLoadedUnitsList.
    /// </summary>
    public Dictionary<string, object?> DumpAllVisibleAddons(AddonDumpOptions opts, int maxAddons = 40)
    {
        var result = new Dictionary<string, object?>();
        try
        {
            var mgr = RaptureAtkUnitManager.Instance();
            if (mgr == null) return result;

            var list = &mgr->AllLoadedUnitsList;
            var entries = list->Entries;
            var count = Math.Min((int)list->Count, entries.Length);
            var seen = new HashSet<string>(StringComparer.Ordinal);

            for (var i = 0; i < count && result.Count < maxAddons; i++)
            {
                try
                {
                    var addon = entries[i].Value;
                    if (addon == null) continue;
                    if (!addon->IsVisible) continue;

                    var name = addon->NameString;
                    if (string.IsNullOrEmpty(name)) continue;
                    if (name.StartsWith('_')) continue;
                    if (!seen.Add(name)) continue;

                    var addonPtr = _gameGui.GetAddonByName(name, 1);
                    if (addonPtr.IsNull) continue;

                    var dump = DumpAddon(name, addonPtr, opts);
                    try
                    {
                        result[name] = JToken.Parse(dump.Json);
                    }
                    catch
                    {
                        result[name] = dump.Json;
                    }
                }
                catch (Exception ex)
                {
                    _log.Debug($"[SNAPSHOT] Visible addon #{i} failed: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"[SNAPSHOT] DumpAllVisibleAddons failed: {ex.Message}");
        }

        return result;
    }

    /// <summary>
    /// Reads the Dalamud AtkValue wrappers of an add-on into a serializable form.
    /// </summary>
    public static IReadOnlyList<AtkValueRecord> ReadAtkValues(AtkUnitBasePtr addonPtr, int max)
    {
        var values = new List<AtkValueRecord>();
        try
        {
            if (addonPtr.IsNull || addonPtr.AtkValues == null) return values;

            var list = addonPtr.AtkValues.Cast<object>().ToList();
            for (var i = 0; i < list.Count && i < max; i++)
            {
                var val = list[i];
                var valType = val.GetType();
                var typeName = "Unknown";
                var valueStr = "";
                try
                {
                    var valueTypeProp = valType.GetProperty("ValueType");
                    if (valueTypeProp != null)
                        typeName = valueTypeProp.GetValue(val)?.ToString() ?? "Unknown";

                    var getValueMethod = valType.GetMethod("GetValue");
                    if (getValueMethod != null)
                        valueStr = getValueMethod.Invoke(val, null)?.ToString() ?? "";
                    else
                        valueStr = val.ToString() ?? "";
                }
                catch
                {
                    valueStr = val.ToString() ?? "";
                }

                values.Add(new AtkValueRecord { Index = i, Type = typeName, Value = valueStr });
            }
        }
        catch (Exception)
        {
            return values;
        }
        return values;
    }

    private static void AddListData(Dictionary<string, object?> target, AtkComponentList* list)
    {
        if (list == null) return;

        target["ListLength"] = list->ListLength;
        target["SelectedItemIndex"] = list->SelectedItemIndex;
        target["FirstVisibleItemIndex"] = list->FirstVisibleItemIndex;
        target["PendingFirstVisibleItemIndex"] = list->PendingFirstVisibleItemIndex;
        target["HoveredItemIndex"] = list->HoveredItemIndex;
        target["HoveredItemIndex2"] = list->HoveredItemIndex2;
        target["HoveredItemIndex3"] = list->HoveredItemIndex3;
        target["HeldItemIndex"] = list->HeldItemIndex;
        target["DragDropItemIndex"] = list->DragDropItemIndex;
        target["VisibleRowCount"] = list->VisibleRowCount;
        target["ColumnCount"] = list->ColumnCount;
        target["NumVisibleRows"] = list->NumVisibleRows;
        target["NumVisibleColumns"] = list->NumVisibleColumns;
        target["NumVisibleItems"] = list->NumVisibleItems;
        target["IsVerticalScroll"] = list->IsVerticalScroll;
        target["IsScrollBarEnabled"] = list->IsScrollBarEnabled;
        target["IsScrollBarVisible"] = list->IsScrollBarVisible;
        target["IsItemClickEnabled"] = list->IsItemClickEnabled;
        target["IsItemInteractionEnabled"] = list->IsItemInteractionEnabled;
        target["IsDroppingDisabled"] = list->IsDroppingDisabled;
        target["ComponentType"] = list->GetComponentType().ToString();

        var labels = new List<string>();
        try
        {
            var count = Math.Min(list->ListLength, 100);
            for (var i = 0; i < count; i++)
            {
                try { labels.Add(list->GetItemLabel(i).ToString() ?? ""); }
                catch { labels.Add("<unreadable>"); }
            }
        }
        catch (Exception ex)
        {
            target["ItemLabelsError"] = ex.Message;
        }
        target["ItemLabels"] = labels;
    }

    private static void AddNumericInputData(Dictionary<string, object?> target, AtkComponentNumericInput* input)
    {
        if (input == null) return;
        target["NumericInput"] = new Dictionary<string, object?>
        {
            ["Value"] = input->Value,
            ["ValueBeforeInput"] = input->ValueBeforeInput,
            ["Digits"] = input->Digits,
            ["WrapValue"] = input->WrapValue,
            ["EnableTextInput"] = input->EnableTextInput,
            ["EnableOperationGuide"] = input->EnableOperationGuide,
            ["AddZeroPadding"] = input->AddZeroPadding,
            ["Suffix"] = SafeCString(input->Suffix),
            ["IsActive"] = input->IsActive,
            ["ComponentType"] = input->GetComponentType().ToString()
        };
    }

    private static string SafeCString(InteropGenerator.Runtime.CStringPointer ptr)
    {
        try { return ptr.ToString() ?? ""; }
        catch { return "<unreadable>"; }
    }

    private Dictionary<string, object?> DumpSelectString(AtkUnitBase* addon)
    {
        var result = new Dictionary<string, object?>();
        try
        {
            var selectString = (AddonSelectString*)addon;
            // AddonSelectString.PopupMenu is PopupMenuDerive, which embeds PopupMenu at offset 0x0.
            var popup = (PopupMenu*)&selectString->PopupMenu;

            result["PopupMenuAddress"] = "0x" + ((ulong)popup).ToString("X");
            result["EntryCount"] = popup->EntryCount;
            result["Owner"] = "0x" + ((ulong)popup->Owner).ToString("X");
            result["Window"] = "0x" + ((ulong)popup->Window).ToString("X");
            result["List"] = "0x" + ((ulong)popup->List).ToString("X");

            var entries = new List<string>();
            if (popup->EntryNames != null)
            {
                var count = Math.Min(popup->EntryCount, 64);
                for (var i = 0; i < count; i++)
                {
                    try { entries.Add(popup->EntryNames[i].ToString() ?? ""); }
                    catch { entries.Add("<unreadable>"); }
                }
            }
            result["EntryNames"] = entries;

            if (popup->List != null)
            {
                var listData = new Dictionary<string, object?>();
                AddListData(listData, popup->List);
                result["ListData"] = listData;
            }
        }
        catch (Exception ex)
        {
            result["Error"] = ex.Message;
        }
        return result;
    }

    private Dictionary<string, object?> DumpSelectIconString(AtkUnitBase* addon)
    {
        var result = new Dictionary<string, object?>();
        try
        {
            var selectIconString = (AddonSelectIconString*)addon;
            var popup = (PopupMenu*)&selectIconString->PopupMenu;

            result["PopupMenuAddress"] = "0x" + ((ulong)popup).ToString("X");
            result["EntryCount"] = popup->EntryCount;
            result["Owner"] = "0x" + ((ulong)popup->Owner).ToString("X");
            result["Window"] = "0x" + ((ulong)popup->Window).ToString("X");
            result["List"] = "0x" + ((ulong)popup->List).ToString("X");

            var entries = new List<string>();
            if (popup->EntryNames != null)
            {
                var count = Math.Min(popup->EntryCount, 64);
                for (var i = 0; i < count; i++)
                {
                    try { entries.Add(popup->EntryNames[i].ToString() ?? ""); }
                    catch { entries.Add("<unreadable>"); }
                }
            }
            result["EntryNames"] = entries;

            if (popup->List != null)
            {
                var listData = new Dictionary<string, object?>();
                AddListData(listData, popup->List);
                result["ListData"] = listData;
            }
        }
        catch (Exception ex)
        {
            result["Error"] = ex.Message;
        }
        return result;
    }

    private Dictionary<string, object?> DumpRetainerSell(AtkUnitBase* addon)
    {
        var result = new Dictionary<string, object?>();
        try
        {
            var retainerSell = (AddonRetainerSell*)addon;

            result["Confirm"] = retainerSell->Confirm != null ? "0x" + ((ulong)retainerSell->Confirm).ToString("X") : null;
            result["Cancel"] = retainerSell->Cancel != null ? "0x" + ((ulong)retainerSell->Cancel).ToString("X") : null;
            result["ComparePrices"] = retainerSell->ComparePrices != null ? "0x" + ((ulong)retainerSell->ComparePrices).ToString("X") : null;
            result["ItemIcon"] = retainerSell->ItemIcon != null ? "0x" + ((ulong)retainerSell->ItemIcon).ToString("X") : null;
            result["AskingPrice"] = retainerSell->AskingPrice != null ? "0x" + ((ulong)retainerSell->AskingPrice).ToString("X") : null;
            result["Quantity"] = retainerSell->Quantity != null ? "0x" + ((ulong)retainerSell->Quantity).ToString("X") : null;
            result["ItemName"] = retainerSell->ItemName != null ? "0x" + ((ulong)retainerSell->ItemName).ToString("X") : null;
            result["Total"] = retainerSell->Total != null ? "0x" + ((ulong)retainerSell->Total).ToString("X") : null;
            result["Tax"] = retainerSell->Tax != null ? "0x" + ((ulong)retainerSell->Tax).ToString("X") : null;

            if (retainerSell->AskingPrice != null)
            {
                result["AskingPriceValue"] = retainerSell->AskingPrice->Value;
                result["AskingPriceDigits"] = retainerSell->AskingPrice->Digits;
            }
            if (retainerSell->Quantity != null)
            {
                result["QuantityValue"] = retainerSell->Quantity->Value;
                result["QuantityDigits"] = retainerSell->Quantity->Digits;
            }
            if (retainerSell->Confirm != null)
                result["ConfirmType"] = retainerSell->Confirm->GetComponentType().ToString();
            if (retainerSell->AskingPrice != null)
                result["AskingPriceType"] = retainerSell->AskingPrice->GetComponentType().ToString();
            if (retainerSell->ItemName != null)
            {
                try { result["ItemNameText"] = retainerSell->ItemName->NodeText.ToString() ?? ""; }
                catch { }
            }
            if (retainerSell->Total != null)
            {
                try { result["TotalText"] = retainerSell->Total->NodeText.ToString() ?? ""; }
                catch { }
            }
            if (retainerSell->Tax != null)
            {
                try { result["TaxText"] = retainerSell->Tax->NodeText.ToString() ?? ""; }
                catch { }
            }
        }
        catch (Exception ex)
        {
            result["Error"] = ex.Message;
        }
        return result;
    }

    private Dictionary<string, object?> DumpInputNumeric(AtkUnitBase* addon)
    {
        var result = new Dictionary<string, object?>();
        try
        {
            var input = (AddonInputNumeric*)addon;
            result["OkButton"] = input->OkButton != null ? "0x" + ((ulong)input->OkButton).ToString("X") : null;
            result["CancelButton"] = input->CancelButton != null ? "0x" + ((ulong)input->CancelButton).ToString("X") : null;
            result["PromptText"] = input->PromptText != null ? "0x" + ((ulong)input->PromptText).ToString("X") : null;
            result["NumericInput"] = input->NumericInput != null ? "0x" + ((ulong)input->NumericInput).ToString("X") : null;
            if (input->PromptText != null)
            {
                try { result["PromptTextValue"] = input->PromptText->NodeText.ToString() ?? ""; }
                catch { }
            }
            if (input->NumericInput != null)
            {
                var num = new Dictionary<string, object?>();
                AddNumericInputData(num, input->NumericInput);
                result["NumericInputData"] = num;
            }
        }
        catch (Exception ex)
        {
            result["Error"] = ex.Message;
        }
        return result;
    }

    private Dictionary<string, object?> DumpCutSceneSelectString(AtkUnitBase* addon)
    {
        var result = new Dictionary<string, object?>();
        try
        {
            var cutscene = (AddonCutSceneSelectString*)addon;
            result["OptionList"] = cutscene->OptionList != null ? "0x" + ((ulong)cutscene->OptionList).ToString("X") : null;
            if (cutscene->OptionList != null)
            {
                var listData = new Dictionary<string, object?>();
                AddListData(listData, cutscene->OptionList);
                result["ListData"] = listData;
            }
        }
        catch (Exception ex)
        {
            result["Error"] = ex.Message;
        }
        return result;
    }

    private Dictionary<string, object?> DumpShop(AtkUnitBase* addon)
    {
        var result = new Dictionary<string, object?>();
        try
        {
            var shop = (AddonShop*)addon;
            if (shop->BuyList != null)
            {
                var listData = new Dictionary<string, object?>();
                AddListData(listData, shop->BuyList);
                result["BuyList"] = listData;
            }
            if (shop->BuybackList != null)
            {
                var listData = new Dictionary<string, object?>();
                AddListData(listData, shop->BuybackList);
                result["BuybackList"] = listData;
            }
        }
        catch (Exception ex)
        {
            result["Error"] = ex.Message;
        }
        return result;
    }

    private static List<object> DumpNodes(AtkUnitBase* addon, int maxNodes, ref int nodeCount)
    {
        var result = new List<object>();
        var uld = &addon->UldManager;
        if (uld->NodeList == null)
            return result;

        var count = Math.Min((int)uld->NodeListCount, Math.Max(1, maxNodes));
        nodeCount = count;

        for (var i = 0; i < count; i++)
        {
            var node = uld->NodeList[i];
            if (node == null) continue;

            var info = new Dictionary<string, object?>
            {
                ["Index"] = i,
                ["NodeId"] = node->NodeId,
                ["Type"] = node->Type.ToString(),
                ["TypeId"] = (ushort)node->Type,
                ["ParentNodeId"] = node->ParentNode != null ? node->ParentNode->NodeId : 0,
                ["ChildCount"] = node->ChildCount,
                ["X"] = node->X,
                ["Y"] = node->Y,
                ["Width"] = node->Width,
                ["Height"] = node->Height,
                ["NodeFlags"] = node->NodeFlags.ToString()
            };

            try
            {
                // Use the game's own component resolver instead of comparing node->Type
                // against NodeType.Component (runtime component node type values differ).
                var component = node->GetComponent();
                if (component != null)
                {
                    info["Component"] = "0x" + ((ulong)component).ToString("X");
                    var componentType = component->GetComponentType();
                    info["ComponentType"] = componentType.ToString();

                    if (componentType == ComponentType.List)
                    {
                        var listData = new Dictionary<string, object?>();
                        AddListData(listData, (AtkComponentList*)component);
                        info["ListData"] = listData;
                    }
                    else if (componentType == ComponentType.NumericInput)
                    {
                        AddNumericInputData(info, (AtkComponentNumericInput*)component);
                    }
                    else if (componentType == ComponentType.Button)
                    {
                        var button = (AtkComponentButton*)component;
                        info["ButtonEnabled"] = button->IsEnabled;
                        info["ButtonChecked"] = button->IsChecked;
                    }
                }
                else if (node->Type == NodeType.Text)
                {
                    var textNode = (AtkTextNode*)node;
                    info["Text"] = textNode->NodeText.ToString();
                }
            }
            catch (Exception ex)
            {
                info["NodeError"] = ex.Message;
            }

            // Registered native events on this node (AtkResNode.AtkEventManager.Event linked list).
            try
            {
                var events = new List<object>();
                var evt = node->AtkEventManager.Event;
                var guard = 0;
                while (evt != null && guard++ < 32)
                {
                    events.Add(new
                    {
                        EventType = evt->State.EventType.ToString(),
                        EventTypeId = (int)evt->State.EventType,
                        Param = evt->Param,
                        Listener = "0x" + ((ulong)evt->Listener).ToString("X"),
                        Target = "0x" + ((ulong)evt->Target).ToString("X"),
                        NodeId = evt->Node != null ? evt->Node->NodeId : 0
                    });
                    evt = evt->NextEvent;
                }
                if (events.Count > 0)
                    info["RegisteredEvents"] = events;
            }
            catch (Exception ex)
            {
                info["EventError"] = ex.Message;
            }

            result.Add(info);
        }

        return result;
    }
}

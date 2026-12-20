// Adapted from DalamudDebugTools (Neofite), https://github.com/Neofite/DalamudDebugTools.
// Reviewed local source snapshot: 2026-12-17, assembly version 1.0.0.0.
#pragma warning disable CA1031 // Formatting native pointers must never throw into the hook.
#pragma warning disable CA1305 // Pointer and hex formatting is locale independent.
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.DebugTools;

/// <summary>
/// Read-only formatter for native ATK event structs (verified FFXIVClientStructs layouts).
/// </summary>
internal static unsafe class EventDataFormatter
{
    public static TraceAtkEvent? DescribeAtkEvent(AtkEvent* atkEvent)
    {
        if (atkEvent == null) return null;
        try
        {
            uint nodeId = 0;
            try
            {
                if (atkEvent->Node != null)
                    nodeId = atkEvent->Node->NodeId;
            }
            catch
            {
                // Node pointer is not dereferenceable; keep the raw pointer only.
            }

            return new TraceAtkEvent
            {
                Node = "0x" + ((ulong)atkEvent->Node).ToString("X"),
                NodeId = nodeId,
                Target = "0x" + ((ulong)atkEvent->Target).ToString("X"),
                Listener = "0x" + ((ulong)atkEvent->Listener).ToString("X"),
                Param = atkEvent->Param,
                NextEvent = "0x" + ((ulong)atkEvent->NextEvent).ToString("X"),
                StateEventType = atkEvent->State.EventType.ToString(),
                StateReturnFlags = atkEvent->State.ReturnFlags,
                StateFlags = atkEvent->State.StateFlags.ToString()
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Dumps the raw bytes of AtkEventData plus every union view (no pointer inside the union
    /// views is dereferenced).
    /// </summary>
    public static (string? Hex, Dictionary<string, object?>? View) DescribeAtkEventData(AtkEventData* data)
    {
        if (data == null) return (null, null);
        try
        {
            var hex = Convert.ToHexString(new ReadOnlySpan<byte>((byte*)data, sizeof(AtkEventData)));

            var view = new Dictionary<string, object?>
            {
                ["MouseData"] = new Dictionary<string, object?>
                {
                    ["PosX"] = data->MouseData.PosX,
                    ["PosY"] = data->MouseData.PosY,
                    ["WheelDirection"] = data->MouseData.WheelDirection,
                    ["ButtonId"] = data->MouseData.ButtonId,
                    ["Modifier"] = data->MouseData.Modifier.ToString()
                },
                ["ValueData"] = new Dictionary<string, object?>
                {
                    ["NewValue"] = data->ValueData.NewValue,
                    ["LastValue"] = data->ValueData.LastValue
                },
                ["FocusData"] = new Dictionary<string, object?>
                {
                    ["ResNode"] = "0x" + ((ulong)data->FocusData.ResNode).ToString("X"),
                    ["CollisionNode"] = "0x" + ((ulong)data->FocusData.CollisionNode).ToString("X"),
                    ["FocusParam"] = data->FocusData.FocusParam
                },
                ["ListItemData"] = new Dictionary<string, object?>
                {
                    ["ListItemRenderer"] = "0x" + ((ulong)data->ListItemData.ListItemRenderer).ToString("X"),
                    ["ListItem"] = "0x" + ((ulong)data->ListItemData.ListItem).ToString("X"),
                    ["SelectedIndex"] = data->ListItemData.SelectedIndex,
                    ["HoveredItemIndex3"] = data->ListItemData.HoveredItemIndex3,
                    ["MouseButtonId"] = data->ListItemData.MouseButtonId,
                    ["MouseModifier"] = data->ListItemData.MouseModifier.ToString()
                },
                ["DragDropData"] = new Dictionary<string, object?>
                {
                    ["DragDropInterface"] = "0x" + ((ulong)data->DragDropData.DragDropInterface).ToString("X"),
                    ["ComponentNode"] = "0x" + ((ulong)data->DragDropData.ComponentNode).ToString("X"),
                    ["MouseButtonId"] = data->DragDropData.MouseButtonId,
                    ["MouseModifier"] = data->DragDropData.MouseModifier.ToString()
                },
                ["AddonControlData"] = new Dictionary<string, object?>
                {
                    ["UnitBase"] = "0x" + ((ulong)data->AddonControlData.UnitBase).ToString("X")
                },
                ["InputData"] = new Dictionary<string, object?>
                {
                    ["InputId"] = data->InputData.InputId,
                    ["State"] = data->InputData.State.ToString(),
                    ["Modifier"] = data->InputData.Modifier.ToString()
                },
                ["LinkData"] = "0x" + ((ulong)data->LinkData).ToString("X"),
                ["RawInputData"] = "0x" + ((ulong)data->RawInputData).ToString("X"),
                ["TimelineData"] = new Dictionary<string, object?>
                {
                    ["LabelId"] = data->TimelineData.LabelId,
                    ["JumpBehavior"] = data->TimelineData.JumpBehavior.ToString()
                }
            };

            return (hex, view);
        }
        catch
        {
            return (null, null);
        }
    }
}

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using System;
using System.Numerics;

namespace AzusSecretVault.Bdth;

/// <summary>Position and rotation controls for the selected housing item.</summary>
internal sealed unsafe class BdthItemControls
{
    private static readonly Vector4 Red = new(1f, 0.2f, 0.2f, 1f);
    private static readonly Vector4 Green = new(0.2f, 1f, 0.2f, 1f);
    private static readonly Vector4 Blue = new(0.2f, 0.2f, 1f, 1f);

    private readonly BdthMemory _memory;
    private readonly BdthSettings _settings;
    private float? _lockX;
    private float? _lockY;
    private float? _lockZ;
    private Vector3? _copyPosition;
    private float? _copyRotation;

    public BdthItemControls(BdthMemory memory, BdthSettings settings)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(settings);
        _memory = memory;
        _settings = settings;
    }

    private float Drag
    {
        get
        {
            _settings.Normalize();
            return _settings.Drag;
        }
    }

    public void Draw()
    {
        var structure = _memory.HousingStructure;
        if (structure == null || structure->ActiveItem == null)
            return;

        if (_memory.TryReadPosition(out var position))
        {
            _memory.Position = position;

            // Handle lock logic.
            if (_lockX.HasValue)
                _memory.Position.X = _lockX.Value;
            if (_lockY.HasValue)
                _memory.Position.Y = _lockY.Value;
            if (_lockZ.HasValue)
                _memory.Position.Z = _lockZ.Value;
            _memory.WritePosition(_memory.Position);
        }

        ImGui.BeginGroup();
        try
        {
            ImGui.PushItemWidth(73f);
            try
            {
                DrawDragCoord("##bdth-xdrag", ref _memory.Position.X);
                DrawDragCoord("##bdth-ydrag", ref _memory.Position.Y);
                DrawDragCoord("##bdth-zdrag", ref _memory.Position.Z);
                ImGui.TextUnformatted("position");

                DrawDragRotate("##bdth-rydrag", ref _memory.Rotation.Y);
                ImGui.TextUnformatted("rotation");
            }
            finally
            {
                ImGui.PopItemWidth();
            }
        }
        finally
        {
            ImGui.EndGroup();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            try
            {
                ImGui.TextUnformatted("Click and drag each to move the selected item.");
                ImGui.TextUnformatted("Change the drag option below to influence how much it moves as you drag.");
            }
            finally
            {
                ImGui.EndTooltip();
            }
        }

        ImGui.SameLine();
        ImGui.BeginGroup();
        try
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Copy))
            {
                _copyPosition = _memory.Position;
                _copyRotation = _memory.Rotation.Y;
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Copy Position & Rotation");

            ImGui.BeginDisabled(_copyPosition is null || _copyRotation is null);
            try
            {
                if (ImGuiComponents.IconButton(FontAwesomeIcon.Paste)
                    && _copyPosition is not null
                    && _copyRotation is not null)
                {
                    _memory.WritePosition(_copyPosition.Value);
                    var rotation = _memory.Rotation;
                    rotation.Y = _copyRotation.Value;
                    _memory.WriteRotation(rotation);
                }

                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Paste Position & Rotation");
            }
            finally
            {
                ImGui.EndDisabled();
            }
        }
        finally
        {
            ImGui.EndGroup();
        }

        DrawInputCoord("x coord##bdth-x", ref _memory.Position.X, ref _lockX, Red);
        DrawInputCoord("y coord##bdth-y", ref _memory.Position.Y, ref _lockY, Green);
        DrawInputCoord("z coord##bdth-z", ref _memory.Position.Z, ref _lockZ, Blue);
        DrawInputRotate("ry degree##bdth-ry", ref _memory.Rotation.Y);
    }

    private bool HandleScrollInput(ref float value)
    {
        if (ImGui.IsMouseHoveringRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax()))
        {
            var delta = ImGui.GetIO().MouseWheel * Drag;
            if (delta != 0f && float.IsFinite(delta) && float.IsFinite(value + delta))
            {
                value += delta;
                return true;
            }
        }

        return false;
    }

    private bool DrawDrag(string name, ref float value)
    {
        var changed = ImGui.DragFloat(name, ref value, Drag);
        ImGui.SameLine(0, 4);
        changed |= HandleScrollInput(ref value);
        return changed;
    }

    private void DrawDragCoord(string name, ref float value)
    {
        if (DrawDrag(name, ref value))
            _memory.WritePosition(_memory.Position);
    }

    private void DrawDragRotate(string name, ref float value)
    {
        if (DrawDrag(name, ref value))
            _memory.WriteRotation(_memory.Rotation);
    }

    private bool DrawInput(string name, ref float value)
    {
        var changed = ImGui.InputFloat(name, ref value, Drag);
        changed |= HandleScrollInput(ref value);
        ImGui.SameLine();
        return changed;
    }

    private void DrawInputCoord(string name, ref float value)
    {
        if (DrawInput(name, ref value))
            _memory.WritePosition(_memory.Position);
    }

    private void DrawInputRotate(string name, ref float value)
    {
        if (DrawInput(name, ref value))
            _memory.WriteRotation(_memory.Rotation);
    }

    private static void DrawCircle(Vector4 color)
    {
        ImGui.SameLine();
        var position = ImGui.GetCursorScreenPos();
        var centerY = position.Y + (ImGui.GetTextLineHeight() / 2f) + 3f;
        ImGui.GetWindowDrawList().AddCircleFilled(
            new Vector2(position.X + 12f, centerY),
            8f,
            ImGui.GetColorU32(color));
        ImGui.Dummy(new Vector2(24f, 24f));
    }

    private void DrawInputCoord(string name, ref float value, ref float? locked, Vector4 color)
    {
        DrawInputCoord(name, ref value);
        var icon = locked is null ? FontAwesomeIcon.Unlock : FontAwesomeIcon.Lock;
        if (ImGuiComponents.IconButton((int)ImGui.GetID(name), icon))
            locked = locked is null ? value : null;
        DrawCircle(color);
    }
}

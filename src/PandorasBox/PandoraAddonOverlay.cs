using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Numerics;

namespace AzusSecretVault.PandorasBox;

/// <summary>
/// Draws an ImGui button on top of a native add-on node. The native add-on keeps its own
/// layout; the overlay only mirrors the position and size of the node it is placed against.
/// </summary>
internal static unsafe class PandoraAddonOverlay
{
    private const float Gap = 12f;
    private const float MinimumWidth = 80f;
    private const float MinimumHeight = 24f;

    /// <summary>
    /// Draws the button and returns true when it was clicked. Nothing is drawn while the
    /// add-on or its anchor is hidden, or while the game interface is hidden.
    /// </summary>
    public static bool DrawButton(
        ModuleContext context,
        string id,
        AtkUnitBase* addon,
        AtkResNode* anchor,
        string label,
        bool replaceAnchor = false,
        Vector2? offset = null,
        Vector2? minimumSize = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);

        if (addon == null || anchor == null || !addon->IsVisible || context.GameGui.GameUiHidden)
            return false;

        var anchorPosition = PandoraNative.GetNodePosition(anchor);
        var anchorSize = new Vector2(anchor->Width, anchor->Height) * PandoraNative.GetNodeScale(anchor);

        var size = minimumSize ?? anchorSize;
        size.X = MathF.Max(size.X, MinimumWidth);
        size.Y = MathF.Max(size.Y, MinimumHeight);

        var position = replaceAnchor
            ? anchorPosition
            : anchorPosition + new Vector2(anchorSize.X + Gap, (anchorSize.Y - size.Y) / 2f);
        if (offset is { } shift)
            position += shift;

        ImGuiHelpers.ForceNextWindowMainViewport();
        ImGuiHelpers.SetNextWindowPosRelativeMainViewport(position);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Vector4.Zero);

        var clicked = false;
        try
        {
            // Begin must be answered by End even when it returns false, otherwise the window
            // stays on the ImGui stack and corrupts every following frame.
            if (ImGui.Begin(
                    $"###pandoraOverlay{id}",
                    ImGuiWindowFlags.NoTitleBar
                    | ImGuiWindowFlags.NoResize
                    | ImGuiWindowFlags.NoMove
                    | ImGuiWindowFlags.NoScrollbar
                    | ImGuiWindowFlags.NoScrollWithMouse
                    | ImGuiWindowFlags.NoSavedSettings
                    | ImGuiWindowFlags.NoFocusOnAppearing
                    | ImGuiWindowFlags.NoNav
                    | ImGuiWindowFlags.NoBackground))
            {
                ImGui.SetCursorPos(Vector2.Zero);
                clicked = ImGui.Button($"{label}##{id}", size);
            }
        }
        finally
        {
            ImGui.End();
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
        }

        return clicked;
    }
}

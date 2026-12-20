using AzusSecretVault.Modules;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiSeStringRenderer;
using Dalamud.Interface.Utility;
using System;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.EnhancedContextMenu;

/// <summary>Side panel for plugin context entries. It follows the open game menu.</summary>
internal sealed class ContextMenuPanel
{
    private readonly EnhancedContextMenuModule _module;
    private readonly EnhancedContextMenuSettings _settings;
    private Vector2 _lastSize = new(220, 80);
    private float _fontScale = 1f;

    public ContextMenuPanel(EnhancedContextMenuModule module, EnhancedContextMenuSettings settings)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(settings);

        _module = module;
        _settings = settings;
    }

    public void Draw()
    {
        if (!_module.TryCopyLevel(out var level))
            return;

        if (!NativeContextMenu.TryGetAnchor(out var anchor))
            return;

        var screen = ImGui.GetIO().DisplaySize;
        var baseSize = ImGui.GetFontSize();
        var target = Math.Clamp(_settings.FontSizePx, 12, 32)
            * Math.Clamp(_settings.FontScalePercent, 100, 300) / 100f;
        _fontScale = baseSize > 0 ? target / baseSize : 1f;

        var gap = 6f;
        var spot = Spot(anchor, _settings.Direction, gap);
        if (!Fits(spot, screen))
        {
            var flipped = Spot(anchor, Opposite(_settings.Direction), gap);
            if (Fits(flipped, screen))
                spot = flipped;
        }

        ImGui.SetNextWindowPos(spot.Position, ImGuiCond.Always, spot.Pivot);

        var maxHeight = MathF.Max(96f, screen.Y - 12f);
        ImGui.SetNextWindowSizeConstraints(
            new Vector2(160 * _fontScale, 0),
            new Vector2(460 * _fontScale, maxHeight));

        ImGui.PushStyleColor(ImGuiCol.WindowBg, _settings.Background);
        ImGui.PushStyleColor(ImGuiCol.Border, _settings.Border);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 4f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 6) * _fontScale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6, 2) * _fontScale);

        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar
            | ImGuiWindowFlags.NoResize
            | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.AlwaysAutoResize
            | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoNav;

        var began = false;
        try
        {
            var visible = ImGui.Begin("Plugin actions###vaultContextMenuActions", flags);
            began = true;
            if (visible)
            {
#pragma warning disable CS0618 // Window font scaling matches the upstream panel behavior.
                ImGui.SetWindowFontScale(_fontScale);
#pragma warning restore CS0618
                DrawLevel(level);
                _lastSize = ImGui.GetWindowSize();
            }
        }
        finally
        {
            if (began)
                ImGui.End();

            ImGui.PopStyleVar(4);
            ImGui.PopStyleColor(2);
        }
    }

    private readonly record struct PanelSpot(Vector2 Position, Vector2 Pivot);

    private PanelSpot Spot(MenuAnchor anchor, ContextMenuPanelDirection direction, float gap)
    {
        var x = anchor.X + _settings.OffsetX;
        var y = anchor.Y + _settings.OffsetY;
        var pivot = Vector2.Zero;
        switch (direction)
        {
            case ContextMenuPanelDirection.Left:
                x = anchor.X - gap + _settings.OffsetX;
                pivot = new Vector2(1f, 0f);
                break;
            case ContextMenuPanelDirection.Up:
                y = anchor.Y - gap + _settings.OffsetY;
                pivot = new Vector2(0f, 1f);
                break;
            case ContextMenuPanelDirection.Down:
                y = anchor.Bottom + gap + _settings.OffsetY;
                break;
            default:
                x = anchor.Right + gap + _settings.OffsetX;
                break;
        }

        return new PanelSpot(new Vector2(x, y), pivot);
    }

    private bool Fits(PanelSpot spot, Vector2 screen)
    {
        var left = spot.Position.X - spot.Pivot.X * _lastSize.X;
        var top = spot.Position.Y - spot.Pivot.Y * _lastSize.Y;
        return left >= 0f
            && top >= 0f
            && left + _lastSize.X <= screen.X
            && top + _lastSize.Y <= screen.Y;
    }

    private static ContextMenuPanelDirection Opposite(ContextMenuPanelDirection direction) => direction switch
    {
        ContextMenuPanelDirection.Left => ContextMenuPanelDirection.Right,
        ContextMenuPanelDirection.Up => ContextMenuPanelDirection.Down,
        ContextMenuPanelDirection.Down => ContextMenuPanelDirection.Up,
        _ => ContextMenuPanelDirection.Left,
    };

    private void DrawLevel(PanelLevel level)
    {
        if (_settings.ShowHeader)
            DrawHeader(string.IsNullOrWhiteSpace(level.Title) ? "Plugin actions" : level.Title);

        var width = Measure(level.Items);
        if (level.Nested && DrawBackRow(width, level.Focused && level.Selected == MenuLevel.BackRow))
            _module.Back();
        for (var i = 0; i < level.Items.Length; i++)
        {
            var item = level.Items[i];
            if (DrawEntryRow(i, item, width, level.Focused && i == level.Selected))
                _module.Execute(i);
        }
    }

    private void DrawHeader(string title)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, _settings.HeaderText);
        ImGui.TextUnformatted(title);
        ImGui.PopStyleColor();
        ImGui.Separator();
    }

    private float Measure(IMenuItem[] items)
    {
        var width = 200f * _fontScale;
        foreach (var item in items)
        {
            var text = item.Name?.TextValue ?? "";
            var row = ImGui.CalcTextSize(text).X + 56f * _fontScale;
            if (row > width)
                width = row;
        }

        return MathF.Min(width, 420f * _fontScale);
    }

    private bool DrawBackRow(float width, bool selected)
    {
        const string label = "< Back";
        var height = ImGui.GetTextLineHeight() + 6f * _fontScale;
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##vaultContextMenuBack", new Vector2(width, height));
        if (selected)
            ImGui.SetScrollHereY(0.5f);
        var active = ImGui.IsItemHovered() || selected;
        if (active)
        {
            ImGui.GetWindowDrawList().AddRectFilled(
                ImGui.GetItemRectMin(),
                ImGui.GetItemRectMax(),
                ImGui.GetColorU32(_settings.BackgroundActive));
        }

        DrawListText(
            pos + new Vector2(6, 3) * _fontScale,
            Packed(active ? _settings.TextActive : _settings.Text),
            label);
        return clicked;
    }

    private bool DrawEntryRow(int index, IMenuItem item, float width, bool selected)
    {
        var height = ImGui.GetTextLineHeight() + 6f * _fontScale;
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##vaultContextMenuItem{index}", new Vector2(width, height));
        if (selected)
            ImGui.SetScrollHereY(0.5f);
        var next = ImGui.GetCursorPos();
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var hovered = ImGui.IsItemHovered();
        var enabled = MenuLevel.CanRun(item);
        var active = (hovered || selected) && enabled;
        if (active)
        {
            ImGui.GetWindowDrawList().AddRectFilled(
                min,
                max,
                ImGui.GetColorU32(_settings.BackgroundActive));
        }

        var text = active ? _settings.TextActive : _settings.Text;
        var style = new SeStringDrawParams
        {
            Opacity = enabled ? 1f : 0.45f,
            Color = ColorHelpers.RgbaVector4ToUint(text),
            ScreenOffset = pos + new Vector2(6, 3) * _fontScale,
            TargetDrawList = ImGui.GetWindowDrawList(),
            Font = ImGui.GetFont(),
            FontSize = ImGui.GetFontSize(),
            Edge = false,
            Shadow = false,
        };
        ImGuiHelpers.SeStringWrapped(DisplayName(item).Encode(), style);
        ImGui.SetCursorPos(next);

        if (item.IsSubmenu)
            DrawChevron(min, max, Packed(text, enabled ? 1f : 0.45f));

        return clicked && enabled;
    }

    private void DrawChevron(Vector2 min, Vector2 max, uint color)
    {
        const string text = ">";
        var size = ImGui.CalcTextSize(text);
        var pos = new Vector2(max.X - size.X - 8f * _fontScale, min.Y + (max.Y - min.Y - size.Y) * 0.5f);
        DrawListText(pos, color, text);
    }

    private static void DrawListText(Vector2 pos, uint color, string text)
    {
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize(), pos, color, text);
    }

    private static uint Packed(Vector4 color, float opacity = 1f) =>
        ImGui.GetColorU32(new Vector4(color.X, color.Y, color.Z, color.W * opacity));

    private SeString DisplayName(IMenuItem item)
    {
        if (!item.Prefix.HasValue)
        {
            item.Prefix = IMenuItem.DalamudDefaultPrefix;
            item.PrefixColor = IMenuItem.DalamudDefaultPrefixColor;
        }

        var name = item.Name ?? new SeString();
        if (_settings.OverridePluginTextColor)
            name = WithoutForeground(name);

        // Values outside SeIconChar are strip markers. The game menu removes them before display.
        if (item.Prefix is not { } prefix || !Enum.IsDefined(prefix))
            return name;

        var icon = $"{prefix.ToIconString()} ";
        var builder = new SeStringBuilder();
        if (_settings.OverridePluginTextColor)
            builder.AddText(icon);
        else
            builder.AddUiForeground(icon, item.PrefixColor);

        return builder.Append(name).Build();
    }

    private static SeString WithoutForeground(SeString source)
    {
        if (!source.Payloads.Any(payload => payload is UIForegroundPayload))
            return source;

        return new SeString(source.Payloads.Where(payload => payload is not UIForegroundPayload).ToList());
    }
}

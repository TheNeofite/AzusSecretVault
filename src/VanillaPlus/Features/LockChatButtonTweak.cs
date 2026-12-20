using AzusSecretVault.Core;
using AzusSecretVault.PandorasBox;
using AzusSecretVault.Tweaks;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Numerics;

namespace AzusSecretVault.VanillaPlus.Features;

/// <summary>
/// Adds a padlock button to the chat windows. While locked, the chat windows can no longer be
/// dragged. Port of the upstream Lock Chat Button modification.
/// </summary>
internal sealed unsafe class LockChatButtonTweak : TweakDefinition
{
    public const string FeatureId = "LockChatButton";

    // The main chat log, with the node the button is placed next to. The tab panels are part of
    // the same window and get no button of their own.
    private const string ChatLogAddon = "ChatLog";
    private const uint AnchorNodeId = 11;

    private Hook<AtkUnitBase.Delegates.MoveDelta>? _moveDeltaHook;

    public LockChatButtonTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Lock chat button";

    public override string Description =>
        "Adds a padlock button to the chat windows; while locked, the chat windows cannot be dragged.";

    private bool IsLocked
    {
        get => Config[nameof(IsLocked)]?.Type == JTokenType.Boolean && Config.Value<bool>(nameof(IsLocked));
        set
        {
            Config[nameof(IsLocked)] = value;
            SaveConfig();
        }
    }

    protected override void OnEnable()
    {
        Track(Context.SubscribeUiDraw(DrawOverlay));

        var address = (nint)AtkUnitBase.MemberFunctionPointers.MoveDelta;
        if (address == nint.Zero)
        {
            Context.PluginLog.Warning($"{Id}: the MoveDelta address is unavailable in this game version.");
            return;
        }

        _moveDeltaHook = Context.GameInteropProvider.HookFromAddress<AtkUnitBase.Delegates.MoveDelta>(
            address, OnMoveDelta);
        Track(_moveDeltaHook);
        _moveDeltaHook.Enable();
    }

    protected override void OnDisable()
    {
        // The hook is disposed by the tracked resource cleanup.
        _moveDeltaHook = null;
    }

    private void DrawOverlay()
    {
        var addon = (AtkUnitBase*)Context.GameGui.GetAddonByName(ChatLogAddon, 1).Address;
        if (addon == null || !addon->IsVisible || Context.GameGui.GameUiHidden)
            return;

        var anchor = addon->GetNodeById(AnchorNodeId);
        if (anchor == null)
            return;

        if (DrawLockButton(anchor))
            IsLocked = !IsLocked;
    }

    /// <summary>Draws the padlock icon on top of its anchor node and returns true when clicked.</summary>
    private bool DrawLockButton(AtkResNode* anchor)
    {
        const float gap = 32f;
        // Small downward nudge so the padlock sits on the same line as the chat's system buttons.
        const float verticalNudge = 2f;
        var anchorPosition = PandoraNative.GetNodePosition(anchor);
        var anchorSize = new Vector2(anchor->Width, anchor->Height) * PandoraNative.GetNodeScale(anchor);
        var size = new Vector2(28f, 24f);
        var position = anchorPosition + new Vector2(anchorSize.X + gap, ((anchorSize.Y - size.Y) / 2f) + verticalNudge);

        ImGuiHelpers.ForceNextWindowMainViewport();
        ImGuiHelpers.SetNextWindowPosRelativeMainViewport(position);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Vector4.Zero);

        var clicked = false;
        try
        {
            if (ImGui.Begin("###lockChatButton",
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
                var icon = IsLocked ? FontAwesomeIcon.Lock : FontAwesomeIcon.Unlock;
                // Red closed padlock while locked, green open padlock while unlocked.
                var iconColor = IsLocked
                    ? new Vector4(0.95f, 0.42f, 0.35f, 1f)
                    : new Vector4(0.42f, 0.90f, 0.45f, 1f);
                ImGui.PushStyleColor(ImGuiCol.Text, iconColor);
                clicked = ImGuiComponents.IconButton((int)ImGui.GetID("lockChatButton"), icon);
                ImGui.PopStyleColor();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(IsLocked ? "Chat locked - click to unlock" : "Chat unlocked - click to lock");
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

    private bool OnMoveDelta(AtkUnitBase* addon, short* xDelta, short* yDelta)
    {
        try
        {
            if (IsLocked && addon != null && addon->NameString.StartsWith("ChatLog", StringComparison.Ordinal))
            {
                *xDelta = 0;
                *yDelta = 0;
                return false;
            }
        }
#pragma warning disable CA1031 // A hook must never let an exception escape into the game.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, $"{Id}: the move check failed.");
        }
#pragma warning restore CA1031

        return _moveDeltaHook!.Original(addon, xDelta, yDelta);
    }
}

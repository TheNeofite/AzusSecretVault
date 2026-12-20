using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Globalization;
using System.Numerics;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Hides, moves or recolours parts of the cast bar and adds a slide-cast marker.</summary>
internal sealed unsafe class CastBarAdjustments : SimpleTweak
{
    private Hook<CastBarOnUpdateDelegate>? _hook;

    public CastBarAdjustments(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@CastBarAdjustments";

    public override string Name => "Cast Bar Adjustments";

    public override string Description => "Allow hiding or moving specific parts of the castbar.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _hook = AddHook<CastBarOnUpdateDelegate>("48 83 EC 38 48 8B 92", CastBarOnUpdateDetour);
    }

    protected override void OnDisable() => UpdateCastBar(null, reset: true);

    public override void DrawSettings()
    {
        var changed = false;
        changed |= DrawBool("RemoveCastingText", "Hide 'Casting' Text");
        changed |= DrawBool("RemoveIcon", "Hide Icon");
        changed |= DrawBool("RemoveInterruptedText", "Hide Interrupted Text");
        changed |= DrawBool("RemoveCounter", "Hide Countdown Text");

        if (GetBool("RemoveCastingText") && !GetBool("RemoveCounter"))
        {
            changed |= DrawAlignment("AlignCounter", "Align Countdown Text", CastAlignment.Right);
            changed |= DrawOffset("OffsetCounter", "Offset##counterOffset");
        }

        changed |= DrawBool("RemoveName", "Hide Ability Name");
        if (!GetBool("RemoveName"))
        {
            changed |= DrawAlignment("AlignName", "Align Ability Name");
            changed |= DrawOffset("OffsetName", "Offset##nameOffset");
        }

        changed |= DrawBool("SlideCast", "Show SlideCast Marker");
        if (GetBool("SlideCast"))
        {
            ImGui.Indent();
            ImGui.Indent();
            changed |= DrawBool("ClassicSlideCast", "Classic Mode");
            if (GetBool("ClassicSlideCast"))
            {
                ImGui.Indent();
                ImGui.Indent();
                changed |= DrawSliderInt("ClassicSlideCastWidth", "Width", 1, 10, 3);
                changed |= DrawSliderInt("ClassicSlideCastOverHeight", "Extra Height", 0, 20, 0);
                ImGui.Unindent();
                ImGui.Unindent();
            }

            changed |= DrawSliderInt("SlideCastAdjust", "SlideCast Offset Time", 0, 1000, 500);
            changed |= DrawColor("SlideCastColor", "SlideCast Marker Colour", new Vector4(0.8f, 0.3f, 0.3f, 1f));
            changed |= DrawColor("SlideCastReadyColor", "SlideCast Ready Colour", new Vector4(0.3f, 0.8f, 0.3f, 1f));
            ImGui.Unindent();
            ImGui.Unindent();
        }

        if (changed)
            UpdateCastBar(null, reset: true);
    }

    private bool DrawBool(string key, string label)
    {
        var value = GetBool(key);
        if (!ImGui.Checkbox(label + "##castBar" + key, ref value))
            return false;

        SetValue(key, value);
        SaveConfig();
        return true;
    }

    private bool DrawSliderInt(string key, string label, int min, int max, int fallback)
    {
        var value = GetInt(key, fallback);
        ImGui.SetNextItemWidth(100f);
        if (!ImGui.SliderInt(label + "##castBar" + key, ref value, min, max))
            return false;

        SetValue(key, value);
        SaveConfig();
        return true;
    }

    private bool DrawOffset(string key, string label)
    {
        var value = GetVector2(key, Vector2.Zero);
        ImGui.SetNextItemWidth(200f);
        if (!ImGui.SliderFloat2(label, ref value, -100f, 100f, "%.0f"))
            return false;

        SetValue(key, Vector2.Clamp(value, new Vector2(-100f), new Vector2(100f)));
        SaveConfig();
        return true;
    }

    private bool DrawAlignment(string key, string label, CastAlignment fallback = CastAlignment.Left)
    {
        var value = GetEnum(key, fallback);
        ImGui.SetNextItemWidth(120f);
        if (!ImGui.BeginCombo(label + "##castBar" + key, value.ToString()))
            return false;

        var changed = false;
        foreach (var option in Enum.GetValues<CastAlignment>())
        {
            if (!ImGui.Selectable(option + "##" + key + option, option == value))
                continue;

            SetEnum(key, option);
            SaveConfig();
            changed = true;
        }

        ImGui.EndCombo();
        return changed;
    }

    private bool DrawColor(string key, string label, Vector4 fallback)
    {
        var value = GetVector4(key, fallback);
        if (!ImGui.ColorEdit4(label + "##castBar" + key, ref value))
            return false;

        SetValue(key, value);
        SaveConfig();
        return true;
    }

    private void CastBarOnUpdateDetour(AddonCastBar* castBar, void* a2)
    {
        _hook!.Original(castBar, a2);

        try
        {
            UpdateCastBar(castBar);
        }
#pragma warning disable CA1031 // Cast bar handling must never break the game's cast bar.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "Simple Tweaks: cast bar adjustments failed.");
        }
#pragma warning restore CA1031
    }

    private void UpdateCastBar(AddonCastBar* castBar, bool reset = false)
    {
        if (castBar is null)
        {
            castBar = (AddonCastBar*)GetAddon("CastBar");
            if (castBar is null)
                return;
        }

        if (castBar->AtkUnitBase.UldManager.NodeList is null || castBar->AtkUnitBase.UldManager.NodeListCount < 12)
            return;

        var barNode = castBar->GetNodeById(9);
        var icon = castBar->GetComponentNodeById(8);
        var countdownText = castBar->GetTextNodeById(7);
        var castingText = castBar->GetTextNodeById(6);
        var skillNameText = castBar->GetTextNodeById(4);
        var progressBar = (AtkNineGridNode*)castBar->GetNodeById(11);
        var interruptedText = castBar->GetTextNodeById(2);
        if (barNode is null || icon is null || countdownText is null || castingText is null
            || skillNameText is null || progressBar is null || interruptedText is null)
            return;

        AtkNineGridNode* slideMarker = null;
        AtkImageNode* classicSlideMarker = null;
        for (var i = 0; i < castBar->AtkUnitBase.UldManager.NodeListCount; i++)
        {
            var node = castBar->AtkUnitBase.UldManager.NodeList[i];
            if (node is null)
                continue;

            if (node->NodeId == SimpleTweaksNodeIds.SlideCastMarker)
                slideMarker = (AtkNineGridNode*)node;
            if (node->NodeId == SimpleTweaksNodeIds.ClassicSlideCast)
                classicSlideMarker = (AtkImageNode*)node;
        }

        if (reset)
        {
            icon->AtkResNode.ToggleVisibility(true);
            countdownText->AtkResNode.ToggleVisibility(true);
            castingText->AtkResNode.ToggleVisibility(true);
            skillNameText->AtkResNode.ToggleVisibility(true);

            SimpleTweaksUi.SetSize(&skillNameText->AtkResNode, 170, null);
            SimpleTweaksUi.SetPosition(&skillNameText->AtkResNode, barNode->X + 4, 0);
            SimpleTweaksUi.SetSize(&countdownText->AtkResNode, 42, null);
            SimpleTweaksUi.SetPosition(&countdownText->AtkResNode, 170, 30);
            interruptedText->AtkResNode.SetScale(1, 1);

            if (slideMarker is not null)
                slideMarker->AtkResNode.ToggleVisibility(false);

            if (classicSlideMarker is not null)
            {
                classicSlideMarker->AtkResNode.ToggleVisibility(false);
                if (classicSlideMarker->AtkResNode.PrevSiblingNode is not null)
                    classicSlideMarker->AtkResNode.PrevSiblingNode->NextSiblingNode = classicSlideMarker->AtkResNode.NextSiblingNode;
                if (classicSlideMarker->AtkResNode.NextSiblingNode is not null)
                    classicSlideMarker->AtkResNode.NextSiblingNode->PrevSiblingNode = classicSlideMarker->AtkResNode.PrevSiblingNode;
                castBar->AtkUnitBase.UldManager.UpdateDrawNodeList();
                SimpleTweaksUi.DestroyImageNode(classicSlideMarker);
            }

            countdownText->AlignmentFontType = 0x25;
            skillNameText->AlignmentFontType = 0x03;
            return;
        }

        if (GetBool("RemoveIcon"))
            icon->AtkResNode.ToggleVisibility(false);
        if (GetBool("RemoveName"))
            skillNameText->AtkResNode.ToggleVisibility(false);
        if (GetBool("RemoveCounter"))
            countdownText->AtkResNode.ToggleVisibility(false);
        if (GetBool("RemoveCastingText"))
            castingText->AtkResNode.ToggleVisibility(false);

        if (GetBool("RemoveCastingText") && !GetBool("RemoveCounter"))
        {
            var counterOffset = GetVector2("OffsetCounter", Vector2.Zero);
            countdownText->AlignmentFontType = (byte)(0x20 | (byte)GetEnum("AlignCounter", CastAlignment.Right));
            SimpleTweaksUi.SetSize(&countdownText->AtkResNode, barNode->Width - 8, null);
            SimpleTweaksUi.SetPosition(&countdownText->AtkResNode, barNode->X + 4 + counterOffset.X, 30 + counterOffset.Y);
        }
        else
        {
            countdownText->AlignmentFontType = (byte)(0x20 | (byte)CastAlignment.Right);
            SimpleTweaksUi.SetSize(&countdownText->AtkResNode, 42, null);
            SimpleTweaksUi.SetPosition(&countdownText->AtkResNode, 170, null);
        }

        if (!GetBool("RemoveName"))
        {
            var nameOffset = GetVector2("OffsetName", Vector2.Zero);
            skillNameText->AlignmentFontType = (byte)GetEnum("AlignName", CastAlignment.Left);
            SimpleTweaksUi.SetPosition(&skillNameText->AtkResNode, barNode->X + 4 + nameOffset.X, nameOffset.Y);
            SimpleTweaksUi.SetSize(&skillNameText->AtkResNode, barNode->Width - 8, null);
        }

        if (GetBool("RemoveInterruptedText"))
            interruptedText->AtkResNode.SetScale(0, 0);

        var castTime = castBar->CastTime * 10f;
        if (castTime <= 0f)
            return;

        var slidePercent = (castTime - GetInt("SlideCastAdjust", 500)) / castTime;
        var position = 160f * slidePercent;
        var markerColour = slidePercent * 100f >= castBar->CastPercent
            ? GetVector4("SlideCastColor", new Vector4(0.8f, 0.3f, 0.3f, 1f))
            : GetVector4("SlideCastReadyColor", new Vector4(0.3f, 0.8f, 0.3f, 1f));

        if (GetBool("SlideCast") && !GetBool("ClassicSlideCast"))
        {
            if (classicSlideMarker is not null)
                classicSlideMarker->AtkResNode.ToggleVisibility(false);

            if (slideMarker is null)
            {
                slideMarker = (AtkNineGridNode*)SimpleTweaksUi.CloneNode((AtkResNode*)progressBar);
                if (slideMarker is null)
                    return;

                slideMarker->AtkResNode.NodeId = SimpleTweaksNodeIds.SlideCastMarker;
                var target = castBar->GetNodeById(10);
                if (target is not null)
                {
                    target->PrevSiblingNode = (AtkResNode*)slideMarker;
                    slideMarker->AtkResNode.NextSiblingNode = target;
                    slideMarker->AtkResNode.ParentNode = castBar->GetNodeById(9);
                    castBar->AtkUnitBase.UldManager.UpdateDrawNodeList();
                }
            }

            if (slideMarker is not null)
            {
                slideMarker->AtkResNode.ToggleVisibility(true);
                SimpleTweaksUi.SetSize(&slideMarker->AtkResNode, 168 - (int)position, 20);
                SimpleTweaksUi.SetPosition(&slideMarker->AtkResNode, position - 8, 0);
                slideMarker->AtkResNode.AddRed = (byte)(255 * markerColour.X);
                slideMarker->AtkResNode.AddGreen = (byte)(255 * markerColour.Y);
                slideMarker->AtkResNode.AddBlue = (byte)(255 * markerColour.Z);
                slideMarker->AtkResNode.MultiplyRed = (byte)(255 * markerColour.X);
                slideMarker->AtkResNode.MultiplyGreen = (byte)(255 * markerColour.Y);
                slideMarker->AtkResNode.MultiplyBlue = (byte)(255 * markerColour.Z);
                slideMarker->AtkResNode.Color.A = (byte)(255 * markerColour.W);
                slideMarker->PartId = 0;
                slideMarker->AtkResNode.DrawFlags |= 1;
            }
        }
        else if (GetBool("SlideCast") && GetBool("ClassicSlideCast"))
        {
            if (slideMarker is not null)
                slideMarker->AtkResNode.ToggleVisibility(false);

            if (classicSlideMarker is null)
            {
                classicSlideMarker = SimpleTweaksUi.MakeImageNode(SimpleTweaksNodeIds.ClassicSlideCast, new SimpleTweaksUi.PartInfo(30, 30, 1, 12));
                if (classicSlideMarker is null)
                    return;

                classicSlideMarker->WrapMode = 1;
                classicSlideMarker->Flags = 0;
                classicSlideMarker->AtkResNode.NodeFlags = NodeFlags.AnchorTop | NodeFlags.AnchorLeft;
                classicSlideMarker->AtkResNode.DrawFlags = 0;
                classicSlideMarker->LoadTexture("ui/uld/emjfacemask.tex");
                classicSlideMarker->AtkResNode.ToggleVisibility(true);
                classicSlideMarker->AtkResNode.SetWidth(1);
                classicSlideMarker->AtkResNode.SetHeight(12);
                classicSlideMarker->AtkResNode.SetPositionShort(100, 4);
                classicSlideMarker->AtkResNode.ParentNode = progressBar->AtkResNode.ParentNode;

                var previous = progressBar->AtkResNode.PrevSiblingNode;
                progressBar->AtkResNode.PrevSiblingNode = (AtkResNode*)classicSlideMarker;
                if (previous is not null)
                    previous->NextSiblingNode = (AtkResNode*)classicSlideMarker;
                classicSlideMarker->AtkResNode.PrevSiblingNode = previous;
                classicSlideMarker->AtkResNode.NextSiblingNode = (AtkResNode*)progressBar;
                castBar->AtkUnitBase.UldManager.UpdateDrawNodeList();
            }

            if (classicSlideMarker is not null)
            {
                classicSlideMarker->AtkResNode.ToggleVisibility(true);
                classicSlideMarker->AtkResNode.SetWidth((ushort)GetInt("ClassicSlideCastWidth", 3));
                classicSlideMarker->AtkResNode.SetHeight((ushort)(12 + GetInt("ClassicSlideCastOverHeight") * 2));
                classicSlideMarker->AtkResNode.SetPositionFloat(position, 4 - GetInt("ClassicSlideCastOverHeight"));
                classicSlideMarker->AtkResNode.Color.R = (byte)(255 * markerColour.X);
                classicSlideMarker->AtkResNode.Color.G = (byte)(255 * markerColour.Y);
                classicSlideMarker->AtkResNode.Color.B = (byte)(255 * markerColour.Z);
                classicSlideMarker->AtkResNode.Color.A = (byte)(255 * markerColour.W);
            }
        }
    }

    internal enum CastAlignment : byte
    {
        TopLeft = 0x0,
        Top = 0x1,
        TopRight = 0x2,
        Left = 0x3,
        Center = 0x4,
        Right = 0x5,
        BottomLeft = 0x6,
        Bottom = 0x7,
        BottomRight = 0x8,
    }

    private delegate void CastBarOnUpdateDelegate(AddonCastBar* castBar, void* a2);
}

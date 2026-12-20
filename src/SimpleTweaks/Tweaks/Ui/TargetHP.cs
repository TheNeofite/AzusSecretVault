using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Globalization;
using System.Numerics;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Shows the exact, rounded or percentage hit points of the target and focus target.</summary>
internal sealed unsafe class TargetHP : SimpleTweak
{
    public TargetHP(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@TargetHP";

    public override string Name => "Target HP";

    public override string Description =>
        "Displays the exact (or optionally rounded) value of the target's hitpoints.";

    public override bool HasSettings => true;

    protected override void OnEnable() => OnFramework(OnFrameworkUpdate);

    protected override void OnDisable()
    {
        Update(reset: true);
    }

    public override void DrawSettings()
    {
        var format = GetEnum("DisplayFormat", DisplayFormat.OneDecimalPrecision);
        ImGui.SetNextItemWidth(240f);
        if (ImGui.BeginCombo("Display Format##targetHpFormat", Label(format) + " (" + FormatNumber(5555555, 10000000, format) + ")"))
        {
            foreach (var value in Enum.GetValues<DisplayFormat>())
            {
                if (!ImGui.Selectable(Label(value) + " (" + FormatNumber(5555555, 10000000, value) + ")##targetHpFormatSelect", format == value))
                    continue;

                SetEnum("DisplayFormat", value);
                SaveConfig();
            }

            ImGui.EndCombo();
        }

        DrawBool("AlignLeft", "Align Left##targetHpAlignLeft");

        var position = GetVector2("Position", Vector2.Zero);
        ImGui.SetNextItemWidth(150f);
        if (ImGui.InputFloat("X Offset##targetHpPositionX", ref position.X, 1f, 5f, "%.0f"))
        {
            SetValue("Position", position);
            SaveConfig();
        }

        ImGui.SetNextItemWidth(150f);
        if (ImGui.InputFloat("Y Offset##targetHpPositionY", ref position.Y, 1f, 5f, "%.0f"))
        {
            SetValue("Position", position);
            SaveConfig();
        }

        var fontSize = (int)GetByte("FontSize", 14);
        ImGui.SetNextItemWidth(150f);
        if (ImGui.SliderInt("Font Size##targetHpFontSize", ref fontSize, 0, 255))
        {
            SetValue("FontSize", (byte)fontSize);
            SaveConfig();
        }

        var useCustomColor = GetBool("UseCustomColor");
        if (ImGui.Checkbox("Custom Color?##targetHpUseCustomColor", ref useCustomColor))
        {
            SetValue("UseCustomColor", useCustomColor);
            SaveConfig();
        }

        if (useCustomColor)
        {
            ImGui.SameLine();
            var color = GetVector4("CustomColor", Vector4.One);
            if (ImGui.ColorEdit4("##targetHpCustomColor", ref color))
            {
                SetValue("CustomColor", color);
                SaveConfig();
            }
        }

        DrawBool("HideAutoAttack", "Hide Auto Attack Icon");
        DrawBool("NoFocus", "Disable Focus Target HP");

        if (GetBool("NoFocus"))
            return;

        DrawBool("FocusAlignLeft", "Align Left on Focus Target##targetHpFocusAlignLeft");

        var focusPosition = GetVector2("FocusPosition", Vector2.Zero);
        ImGui.SetNextItemWidth(150f);
        if (ImGui.InputFloat("Focus Target X Offset##targetHpFocusPositionX", ref focusPosition.X, 1f, 5f, "%.0f"))
        {
            SetValue("FocusPosition", focusPosition);
            SaveConfig();
        }

        ImGui.SetNextItemWidth(150f);
        if (ImGui.InputFloat("Focus Target Y Offset##targetHpFocusPositionY", ref focusPosition.Y, 1f, 5f, "%.0f"))
        {
            SetValue("FocusPosition", focusPosition);
            SaveConfig();
        }

        var focusFontSize = (int)GetByte("FocusFontSize", 14);
        ImGui.SetNextItemWidth(150f);
        if (ImGui.SliderInt("Focus Font Size##targetHpFocusFontSize", ref focusFontSize, 0, 255))
        {
            SetValue("FocusFontSize", (byte)focusFontSize);
            SaveConfig();
        }

        var focusCustomColor = GetBool("FocusUseCustomColor");
        if (ImGui.Checkbox("Custom Color?##targetHpFocusUseCustomColor", ref focusCustomColor))
        {
            SetValue("FocusUseCustomColor", focusCustomColor);
            SaveConfig();
        }

        if (!focusCustomColor)
            return;

        ImGui.SameLine();
        var focusColor = GetVector4("FocusCustomColor", Vector4.One);
        if (ImGui.ColorEdit4("##targetHpFocusCustomColor", ref focusColor))
        {
            SetValue("FocusCustomColor", focusColor);
            SaveConfig();
        }
    }

    private void DrawBool(string key, string label)
    {
        var value = GetBool(key);
        if (!ImGui.Checkbox(label, ref value))
            return;

        SetValue(key, value);
        SaveConfig();
    }

    private void OnFrameworkUpdate() => Update();

    private void Update(bool reset = false)
    {
        var targetManager = Context.TargetManager;
        var target = targetManager.SoftTarget ?? targetManager.Target;
        if (target is not null || reset)
        {
            var ui = GetAddon("_TargetInfo");
            if (ui is not null && (ui->IsVisible || reset))
                UpdateMainTarget(ui, target, reset);

            var splitUi = GetAddon("_TargetInfoMainTarget");
            if (splitUi is not null && (splitUi->IsVisible || reset))
                UpdateMainTargetSplit(splitUi, target, reset);
        }

        var focusTarget = targetManager.FocusTarget;
        if (focusTarget is not null || reset)
        {
            var ui = GetAddon("_FocusTargetInfo");
            if (ui is not null && (ui->IsVisible || reset))
                UpdateFocusTarget(ui, focusTarget, reset);
        }
    }

    private void UpdateMainTarget(AtkUnitBase* unitBase, IGameObject? target, bool reset = false)
    {
        var gauge = unitBase->GetComponentNodeById(19);
        var textNode = unitBase->GetTextNodeById(16);
        var autoAttackNode = unitBase->GetImageNodeById(18);
        if (gauge is null || textNode is null || autoAttackNode is null)
            return;

        var hideAutoAttack = GetBool("HideAutoAttack");
        SimpleTweaksUi.SetSize(&autoAttackNode->AtkResNode, reset || !hideAutoAttack ? 44 : 0, reset || !hideAutoAttack ? 20 : 0);
        UpdateGaugeBar(
            gauge,
            textNode,
            target,
            GetVector2("Position", Vector2.Zero),
            GetBool("UseCustomColor") ? GetVector4("CustomColor", Vector4.One) : null,
            GetByte("FontSize", 14),
            GetBool("AlignLeft"),
            reset);
    }

    private void UpdateFocusTarget(AtkUnitBase* unitBase, IGameObject? target, bool reset = false)
    {
        if (GetBool("NoFocus"))
            reset = true;

        var gauge = unitBase->GetComponentNodeById(18);
        var textNode = unitBase->GetTextNodeById(10);
        if (gauge is null || textNode is null)
            return;

        UpdateGaugeBar(
            gauge,
            textNode,
            target,
            GetVector2("FocusPosition", Vector2.Zero),
            GetBool("FocusUseCustomColor") ? GetVector4("FocusCustomColor", Vector4.One) : null,
            GetByte("FocusFontSize", 14),
            GetBool("FocusAlignLeft"),
            reset);
    }

    private void UpdateMainTargetSplit(AtkUnitBase* unitBase, IGameObject? target, bool reset = false)
    {
        var gauge = unitBase->GetComponentNodeById(13);
        var textNode = unitBase->GetTextNodeById(10);
        var autoAttackNode = unitBase->GetImageNodeById(12);
        if (gauge is null || textNode is null || autoAttackNode is null)
            return;

        var hideAutoAttack = GetBool("HideAutoAttack");
        SimpleTweaksUi.SetSize(&autoAttackNode->AtkResNode, reset || !hideAutoAttack ? 44 : 0, reset || !hideAutoAttack ? 20 : 0);
        UpdateGaugeBar(
            gauge,
            textNode,
            target,
            GetVector2("Position", Vector2.Zero),
            GetBool("UseCustomColor") ? GetVector4("CustomColor", Vector4.One) : null,
            GetByte("FontSize", 14),
            GetBool("AlignLeft"),
            reset);
    }

    private void UpdateGaugeBar(
        AtkComponentNode* gauge,
        AtkTextNode* cloneTextNode,
        IGameObject? target,
        Vector2 positionOffset,
        Vector4? customColor,
        byte fontSize,
        bool alignLeft,
        bool reset)
    {
        if (gauge is null || (ushort)gauge->AtkResNode.Type < 1000)
            return;

        AtkTextNode* textNode = null;
        for (var i = 5; i < gauge->Component->UldManager.NodeListCount; i++)
        {
            var node = gauge->Component->UldManager.NodeList[i];
            if (node is not null && node->Type == NodeType.Text && node->NodeId == SimpleTweaksNodeIds.TargetHp)
            {
                textNode = (AtkTextNode*)node;
                break;
            }
        }

        if (textNode is null && reset)
            return;

        if (textNode is null)
        {
            textNode = (AtkTextNode*)SimpleTweaksUi.CloneNode((AtkResNode*)cloneTextNode);
            if (textNode is null)
                return;

            textNode->AtkResNode.NodeId = SimpleTweaksNodeIds.TargetHp;
            var newStrPtr = SimpleTweaksUi.Alloc(512);
            textNode->NodeText.StringPtr = (byte*)newStrPtr;
            textNode->NodeText.BufSize = 512;
            textNode->NodeText.SetString(string.Empty);

            SimpleTweaksUi.ExpandNodeList(gauge, 1);
            gauge->Component->UldManager.NodeList[gauge->Component->UldManager.NodeListCount++] = (AtkResNode*)textNode;

            var nextNode = gauge->Component->UldManager.RootNode;
            while (nextNode->PrevSiblingNode is not null)
                nextNode = nextNode->PrevSiblingNode;

            textNode->AtkResNode.ParentNode = (AtkResNode*)gauge;
            textNode->AtkResNode.ChildNode = null;
            textNode->AtkResNode.PrevSiblingNode = null;
            textNode->AtkResNode.NextSiblingNode = nextNode;
            nextNode->PrevSiblingNode = (AtkResNode*)textNode;
        }

        if (reset)
        {
            textNode->AtkResNode.ToggleVisibility(false);
            return;
        }

        textNode->AlignmentFontType = (byte)(alignLeft ? AlignmentType.BottomLeft : AlignmentType.BottomRight);
        SimpleTweaksUi.SetPosition(&textNode->AtkResNode, positionOffset.X, positionOffset.Y);
        SimpleTweaksUi.SetSize(&textNode->AtkResNode, gauge->AtkResNode.Width - 5, gauge->AtkResNode.Height);
        textNode->AtkResNode.ToggleVisibility(true);

        if (customColor is null)
        {
            textNode->TextColor = cloneTextNode->TextColor;
        }
        else
        {
            textNode->TextColor.A = (byte)(customColor.Value.W * 255);
            textNode->TextColor.R = (byte)(customColor.Value.X * 255);
            textNode->TextColor.G = (byte)(customColor.Value.Y * 255);
            textNode->TextColor.B = (byte)(customColor.Value.Z * 255);
        }

        textNode->EdgeColor = cloneTextNode->EdgeColor;
        textNode->FontSize = fontSize;

        if (target is ICharacter character)
            textNode->NodeText.SetString(FormatNumber(character.CurrentHp, character.MaxHp));
        else
            textNode->NodeText.SetString(string.Empty);
    }

    private string FormatNumber(uint num, uint max, DisplayFormat? displayFormat = null)
    {
        var format = displayFormat ?? GetEnum("DisplayFormat", DisplayFormat.OneDecimalPrecision);
        var culture = CultureInfo.CurrentCulture;

        if (format >= DisplayFormat.Percent0Decimal)
        {
            var percent = num / (float)max * 100;
            return format switch
            {
                DisplayFormat.Percent0Decimal => percent.ToString("F0", culture) + "%",
                DisplayFormat.Percent1Decimal => percent.ToString("F1", culture) + "%",
                DisplayFormat.Percent2Decimal => percent.ToString("F2", culture) + "%",
                _ => percent.ToString(culture) + "%",
            };
        }

        if (max != 0)
            return FormatNumber(num, 0, format) + "/" + FormatNumber(max, 0, format);

        if (format == DisplayFormat.FullNumber)
            return num.ToString(culture);
        if (format == DisplayFormat.FullNumberSeparators)
            return num.ToString("N0", culture);

        var numberFormat = format switch
        {
            DisplayFormat.OneDecimalPrecision => "F1",
            DisplayFormat.TwoDecimalPrecision => "F2",
            _ => "F0",
        };

        return num switch
        {
            >= 1000000 => (num / 1000000f).ToString(numberFormat, culture) + "M",
            >= 1000 => (num / 1000f).ToString(numberFormat, culture) + "K",
            _ => num.ToString(culture),
        };
    }

    private static string Label(DisplayFormat format) => format switch
    {
        DisplayFormat.FullNumber => "Full Number",
        DisplayFormat.FullNumberSeparators => "Full Number, with Separators",
        DisplayFormat.ZeroDecimalPrecision => "Short Number",
        DisplayFormat.OneDecimalPrecision => "1 Decimal",
        DisplayFormat.TwoDecimalPrecision => "2 Decimal",
        DisplayFormat.Percent0Decimal => "Percent, no decimal",
        DisplayFormat.Percent1Decimal => "Percent, 1 decimal",
        DisplayFormat.Percent2Decimal => "Percent, 2 decimal",
        _ => format.ToString(),
    };

    internal enum DisplayFormat
    {
        FullNumber,
        FullNumberSeparators,
        ZeroDecimalPrecision,
        OneDecimalPrecision,
        TwoDecimalPrecision,

        Percent0Decimal = 1000,
        Percent1Decimal,
        Percent2Decimal,
    }
}

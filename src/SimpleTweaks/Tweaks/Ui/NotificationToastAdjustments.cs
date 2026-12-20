using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Moves, scales or hides the notification toasts shown in the middle of the screen.</summary>
/// <remarks>
/// Upstream suppresses a toast before it is shown through <c>IToastManager.Toast</c>. The Vault's
/// ModuleContext does not expose the toast manager, so this port hides the <c>_WideText</c>
/// addon through the add-on lifecycle and applies the position/scale on the framework update.
/// Text-based exceptions are therefore evaluated one frame after the toast appeared.
/// </remarks>
internal sealed unsafe class NotificationToastAdjustments : SimpleTweak
{
    private string _newException = string.Empty;

    public NotificationToastAdjustments(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@NotificationToastAdjustments";

    public override string Name => "Notification Toast Adjustments";

    public override string Description =>
        "Allows moving or hiding of the notifications that appear in the middle of the screen at various times.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        OnAddon(AddonEvent.PreShow, "_WideText", OnToastPreShow);
        OnAddon(AddonEvent.PostSetup, "_WideText", OnToastSetup);
        OnFramework(OnFrameworkUpdate);
    }

    protected override void OnDisable() => ResetToast();

    public override void DrawSettings()
    {
        var hide = GetBool("Hide");
        if (ImGui.Checkbox("Hide##toastHide", ref hide))
        {
            SetValue("Hide", hide);
            SaveConfig();
        }

        if (hide)
        {
            ImGui.SameLine();
            var showInCombat = GetBool("ShowInCombat");
            if (ImGui.Checkbox("Show in combat##toastShowInCombat", ref showInCombat))
            {
                SetValue("ShowInCombat", showInCombat);
                SaveConfig();
            }
        }

        if (!hide || GetBool("ShowInCombat"))
        {
            DrawInt("Horizontal Offset##toastOffsetX", "OffsetXPosition");
            DrawInt("Vertical Offset##toastOffsetY", "OffsetYPosition");

            var scale = GetFloat("Scale", 1f);
            ImGui.SetNextItemWidth(200f);
            if (ImGui.SliderFloat("##toastScale", ref scale, 0.1f, 5f, "Toast Scale: %.1fx"))
            {
                SetValue("Scale", scale);
                SaveConfig();
            }
        }

        if (hide)
            return;

        ImGui.TextUnformatted("Hide toast if text contains:");
        var exceptions = GetStringList("Exceptions");
        var changed = false;
        for (var i = 0; i < exceptions.Count; i++)
        {
            ImGui.PushID("toastException" + i.ToString(CultureInfo.InvariantCulture));
            var exception = exceptions[i];
            if (ImGui.InputText("##toastTextException", ref exception, 500))
            {
                exceptions[i] = exception;
                changed = true;
            }

            ImGui.SameLine();
            if (ImGui.Button("X##removeToastException"))
            {
                exceptions.RemoveAt(i--);
                changed = true;
            }

            ImGui.PopID();
        }

        ImGui.InputText("##newToastTextException", ref _newException, 500);
        ImGui.SameLine();
        if (ImGui.Button("+##addToastException") && _newException.Length != 0)
        {
            exceptions.Add(_newException);
            _newException = string.Empty;
            changed = true;
        }

        if (!changed)
            return;

        SetStringList("Exceptions", exceptions);
        SaveConfig();
    }

    private void DrawInt(string label, string key)
    {
        ImGui.SetNextItemWidth(100f);
        var value = GetInt(key);
        if (!ImGui.InputInt(label, ref value, 1))
            return;

        SetValue(key, value);
        SaveConfig();
    }

    private void OnToastPreShow(AddonEvent eventType, AddonArgs args)
    {
        if (!GetBool("Hide"))
            return;

        if (GetBool("ShowInCombat") && Context.Condition[ConditionFlag.InCombat])
            return;

        args.PreventOriginal();
    }

    private void OnToastSetup(AddonEvent eventType, AddonArgs args)
    {
        if (GetBool("Hide"))
            return;

        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon is null || addon->RootNode is null)
            return;

        // The addon instance is reused between toasts, so an earlier exception hide has to
        // be undone before the text of the new toast is checked.
        addon->RootNode->ToggleVisibility(true);

        var exceptions = GetStringList("Exceptions");
        if (exceptions.Count == 0)
            return;

        var textBuilder = new System.Text.StringBuilder();
        CollectText(addon->RootNode, textBuilder);
        if (textBuilder.Length == 0)
            return;

        var text = textBuilder.ToString();
        foreach (var exception in exceptions)
        {
            if (!text.Contains(exception, StringComparison.Ordinal))
                continue;

            addon->RootNode->ToggleVisibility(false);
            return;
        }
    }

    private void OnFrameworkUpdate()
    {
        if (!GetBool("Hide") || GetBool("ShowInCombat"))
        {
            UpdateToast(1);
            UpdateToast(2);
        }
    }

    private void UpdateToast(int index)
    {
        var node = GetToastNode(index);
        if (node is null || !node->IsVisible())
            return;

        var scale = GetFloat("Scale", 1f);
        SetOffsetPosition(node, GetInt("OffsetXPosition"), GetInt("OffsetYPosition"), scale);
        node->SetScale(scale, scale);
    }

    private void ResetToast()
    {
        for (var index = 1; index <= 2; index++)
        {
            var node = GetToastNode(index);
            if (node is null)
                continue;

            SetOffsetPosition(node, 0f, 0f, 1f);
            node->SetScale(1, 1);
            node->ToggleVisibility(true);
        }
    }

    private static AtkResNode* GetToastNode(int index)
    {
        var addon = GetAddon("_WideText", index);
        if (addon is null || addon->UldManager.NodeList is null || addon->UldManager.NodeListCount < 4)
            return null;

        return addon->RootNode;
    }

    private static void SetOffsetPosition(AtkResNode* node, float offsetX, float offsetY, float scale)
    {
        var displaySize = ImGui.GetIO().DisplaySize;
        var defaultXPos = (displaySize.X / 2f) - (512f * scale);
        var defaultYPos = (displaySize.Y * 3f / 5f) - (20f * scale);
        SimpleTweaksUi.SetPosition(node, defaultXPos + offsetX, defaultYPos - offsetY);
    }

    private static void CollectText(AtkResNode* node, System.Text.StringBuilder builder)
    {
        if (node is null)
            return;

        if (node->Type == NodeType.Text)
        {
            var textNode = (AtkTextNode*)node;
            var value = textNode->NodeText.StringPtr;
            if (value.Value is not null)
                builder.Append(SimpleTweaksUi.ReadString(value.Value));
        }
        else if ((int)node->Type >= 1000)
        {
            var component = ((AtkComponentNode*)node)->Component;
            if (component is not null)
            {
                for (var i = 0; i < component->UldManager.NodeListCount; i++)
                    CollectText(component->UldManager.NodeList[i], builder);
            }
        }
        else
        {
            CollectText(node->ChildNode, builder);
        }

        CollectText(node->NextSiblingNode, builder);
    }
}

using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Puts the keyboard/gamepad focus on the yes action of confirmation dialogs.</summary>
internal sealed unsafe class AlwaysYes : SimpleTweak
{
    private static readonly string[] AddonNames =
    [
        "SelectYesno",
        "ContentsFinderConfirm",
        "ShopCardDialog",
        "RetainerTaskAsk",
        "RetainerItemTransferList",
        "RetainerTaskResult",
        "MateriaAttachDialog",
        "MaterializeDialog",
        "MateriaRetrieveDialog",
        "MiragePrismRemove",
        "MiragePrismMiragePlateConfirm",
        "SalvageDialog",
        "PurifyResult",
        "LobbyWKTCheck",
        "LobbyDKTWorldList",
        "LobbyDKTCheckExec",
        "ShopExchangeItemDialog",
        "FGSExitDialog",
        "RelicSphereUpgrade",
    ];

    private readonly List<(Action Action, int TicksLeft)> _pending = [];
    private string _newException = string.Empty;

    public AlwaysYes(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@AlwaysYes";

    public override string Name => "Always Yes";

    public override string Description =>
        "Sets the default action in dialog boxes to yes when using confirm (num 0).";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        foreach (var addonName in AddonNames)
            OnAddon(AddonEvent.PostSetup, addonName, OnAddonSetup);

        OnFramework(OnFrameworkUpdate);
    }

    protected override void OnDisable()
    {
        _pending.Clear();
    }

    public override void DrawSettings()
    {
        DrawBool("SelectCheckBox", "Default cursor to the checkbox when one exists and the yes button is disabled", true);
        DrawBool("IgnoreTickedCheckBox", "Ignore the previous setting if the checkbox is ticked", true);

        ImGui.TextUnformatted("Enable for:");
        DrawBool("YesNo", "Most yes/(hold)/no dialogs", true);
        DrawBool("DutyConfirmation", "Duty confirmations", true);
        DrawBool("CardsShop", "TT cards sales", true);
        DrawBool("RetainerVentures", "Retainer ventures", true);
        DrawBool("RetainerEntrustDuplicates", "Retainer entrust duplicates", true);
        DrawBool("MateriaMelds", "Materia melds", true);
        DrawBool("MateriaExtractions", "Materia extractions", true);
        DrawBool("MateriaRetrievals", "Materia retrievals", true);
        DrawBool("GlamourDispels", "Glamour dispels", true);
        DrawBool("Dyes", "Dyes", true);
        DrawBool("Desynthesis", "Desynthesis", true);
        DrawBool("AutomaticAetherialReduction", "Automatic aetherial reduction", true);
        DrawBool("Lobby", "Character selection dialogs", true);
        DrawBool("ItemExchangeConfirmations", "Item exchange confirmations", true);
        DrawBool("BlundervilleExitDialog", "Blunderville exit dialog", true);
        DrawBool("ZodiacWeaponEnhancement", "Zodiac Weapon Enhancement", true);

        DrawExceptions();
    }

    private void DrawBool(string key, string label, bool fallback)
    {
        var value = GetBool(key, fallback);
        if (!ImGui.Checkbox(label + "##alwaysYes" + key, ref value))
            return;

        SetValue(key, value);
        SaveConfig();
    }

    private void DrawExceptions()
    {
        if (!ImGui.CollapsingHeader("Exceptions##AlwaysYes"))
            return;

        var exceptions = GetStringList("ExceptionsYesNo");
        var changed = false;
        ImGui.TextUnformatted("Do not change default if dialog text contains:");
        for (var i = 0; i < exceptions.Count; i++)
        {
            ImGui.PushID("AlwaysYesBlacklist_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var exception = exceptions[i];
            if (ImGui.InputText("##AlwaysYesTextBlacklist", ref exception, 500))
            {
                exceptions[i] = exception;
                changed = true;
            }

            ImGui.SameLine();
            if (ImGui.Button("X##removeAlwaysYesException"))
            {
                exceptions.RemoveAt(i--);
                changed = true;
            }

            ImGui.PopID();
        }

        ImGui.InputText("##AlwaysYesNewTextException", ref _newException, 500);
        ImGui.SameLine();
        if (ImGui.Button("+##addAlwaysYesException") && _newException.Length != 0)
        {
            exceptions.Add(_newException);
            _newException = string.Empty;
            changed = true;
        }

        if (changed)
            SetStringList("ExceptionsYesNo", exceptions);
        if (changed)
            SaveConfig();
    }

    private void OnAddonSetup(AddonEvent eventType, AddonArgs args)
    {
        var addon = args.Addon.Address;
        switch (args.AddonName)
        {
            case "SelectYesno":
                if (GetBool("YesNo", true) && !IsYesnoAnException(addon))
                    DelayedSetFocusYes(addon, 8, 9, 4, 1);
                return;
            case "ContentsFinderConfirm":
                if (GetBool("DutyConfirmation", true))
                    SetFocusYes(addon, 63);
                return;
            case "ShopCardDialog":
                if (GetBool("CardsShop", true))
                    SetFocusYes(addon, 16);
                return;
            case "RetainerTaskAsk":
                if (GetBool("RetainerVentures", true))
                    SetFocusYes(addon, 40);
                return;
            case "RetainerItemTransferList":
                if (GetBool("RetainerEntrustDuplicates", true))
                    SetFocusYes(addon, 7);
                return;
            case "RetainerTaskResult":
                if (GetBool("RetainerVentures", true))
                    SetFocusYes(addon, 20);
                return;
            case "MateriaAttachDialog":
                if (GetBool("MateriaMelds", true))
                    SetFocusYes(addon, 35, null, 39);
                return;
            case "MaterializeDialog":
                if (GetBool("MateriaExtractions", true))
                    SetFocusYes(addon, 13);
                return;
            case "MateriaRetrieveDialog":
                if (GetBool("MateriaRetrievals", true))
                    SetFocusYes(addon, 17);
                return;
            case "MiragePrismRemove":
                if (GetBool("GlamourDispels", true))
                    SetFocusYes(addon, 15);
                return;
            case "MiragePrismMiragePlateConfirm":
                if (GetBool("Dyes", true))
                    SetFocusYes(addon, 6);
                return;
            case "SalvageDialog":
                if (GetBool("Desynthesis", true))
                    DelayedSetFocusYes(addon, 25, null, 24);
                return;
            case "PurifyResult":
                if (GetBool("AutomaticAetherialReduction", true))
                    SetFocusYes(addon, 19);
                return;
            case "LobbyWKTCheck":
                if (GetBool("Lobby", true))
                    SetFocusYes(addon, 4);
                return;
            case "LobbyDKTWorldList":
                if (GetBool("Lobby", true))
                    DelayedSetFocusYes(addon, 25);
                return;
            case "LobbyDKTCheckExec":
                if (GetBool("Lobby", true))
                    DelayedSetFocusYes(addon, 3);
                return;
            case "ShopExchangeItemDialog":
                if (GetBool("ItemExchangeConfirmations", true))
                    SetFocusYes(addon, 18);
                return;
            case "FGSExitDialog":
                if (GetBool("BlundervilleExitDialog", true))
                    SetSpecialFocus(addon, 10, 6);
                return;
            case "RelicSphereUpgrade":
                if (GetBool("ZodiacWeaponEnhancement", true))
                    SetFocusYes(addon, 6);
                return;
        }
    }

    private void OnFrameworkUpdate()
    {
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            var (action, ticksLeft) = _pending[i];
            if (ticksLeft > 0)
            {
                _pending[i] = (action, ticksLeft - 1);
                continue;
            }

            _pending.RemoveAt(i);
            action();
        }
    }

    private void DelayedSetFocusYes(nint addon, uint yesButtonId, uint? yesHoldButtonId = null, uint? checkBoxId = null, int delay = 0)
    {
        SetFocusYes(addon, yesButtonId, yesHoldButtonId, checkBoxId);
        var addonName = ((AtkUnitBase*)addon)->NameString;
        _pending.Add((() =>
        {
            var unitBase = GetAddon(addonName, 1);
            if (unitBase is not null)
                SetFocusYes((nint)unitBase, yesButtonId, yesHoldButtonId, checkBoxId);
        }, delay));
    }

    private void SetFocusYes(nint unitBaseAddress, uint yesButtonId, uint? yesHoldButtonId = null, uint? checkBoxId = null)
    {
        var unitBase = (AtkUnitBase*)unitBaseAddress;
        if (unitBase is null || unitBase->UldManager.LoadedState != AtkLoadState.Loaded)
            return;

        var yesButton = unitBase->GetComponentNodeById(yesButtonId);
        if (yesButton is null)
            return;

        var yesButtonBase = yesButton->Component;
        if (yesButtonBase is null || yesButtonBase->GetComponentType() != ComponentType.Button)
            return;

        var isYesButtonEnabled = ((AtkComponentButton*)yesButtonBase)->IsEnabled;

        var checkBox = checkBoxId is not null ? unitBase->GetComponentNodeById(checkBoxId.Value) : null;
        var checkBoxBase = checkBox is not null ? checkBox->Component : null;
        if (checkBoxBase is not null && checkBoxBase->GetComponentType() != ComponentType.CheckBox)
            return;

        var isCheckBoxVisible = checkBox is not null && checkBox->IsVisible();
        var isCheckBoxTicked = checkBoxBase is not null && ((AtkComponentCheckBox*)checkBoxBase)->IsChecked;

        uint collisionId;
        AtkComponentNode* targetNode;
        if (GetBool("SelectCheckBox", true)
            && !isYesButtonEnabled
            && isCheckBoxVisible
            && (!GetBool("IgnoreTickedCheckBox", true) || !isCheckBoxTicked))
        {
            collisionId = 5;
            targetNode = checkBox;
        }
        else
        {
            var holdButton = yesHoldButtonId is not null ? unitBase->GetComponentNodeById(yesHoldButtonId.Value) : null;
            if (holdButton is not null && !yesButton->IsVisible())
            {
                if (holdButton->Component->GetComponentType() != ComponentType.HoldButton)
                    return;

                collisionId = 7;
                targetNode = holdButton;
            }
            else
            {
                collisionId = 4;
                targetNode = yesButton;
            }
        }

        var targetComponent = targetNode->Component;
        if (targetComponent is null || targetComponent->UldManager.LoadedState != AtkLoadState.Loaded)
            return;

        var yesCollision = targetComponent->GetNodeById(collisionId);
        if (yesCollision is null || yesCollision->GetNodeType() != NodeType.Collision)
            return;

        unitBase->SetFocusNode(yesCollision, true);
    }

    private static void SetSpecialFocus(nint unitBaseAddress, uint buttonId, uint collisionId)
    {
        var unitBase = (AtkUnitBase*)unitBaseAddress;
        if (unitBase is null)
            return;

        var button = unitBase->UldManager.SearchNodeById(buttonId);
        if (button is null)
            return;

        var collision = ((AtkComponentNode*)button)->Component->UldManager.SearchNodeById(collisionId);
        if (collision is null)
            return;

        unitBase->SetFocusNode(collision);
        unitBase->CursorTarget = collision;
    }

    private bool IsYesnoAnException(nint unitBaseAddress)
    {
        var exceptions = GetStringList("ExceptionsYesNo");
        if (exceptions.Count == 0)
            return false;

        var unitBase = (AtkUnitBase*)unitBaseAddress;
        if (unitBase is null)
            return false;

        var textNode = unitBase->GetTextNodeById(2);
        if (textNode is null)
            return false;

        var text = textNode->NodeText.AsReadOnlySeStringSpan().ExtractText().ReplaceLineEndings(string.Empty);
        if (text.Length == 0)
            return false;

        foreach (var exception in exceptions)
        {
            if (text.Contains(exception, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}

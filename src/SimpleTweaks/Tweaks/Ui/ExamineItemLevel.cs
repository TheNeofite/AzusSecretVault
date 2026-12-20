using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System.Globalization;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Shows the average item level of another player in the examine window.</summary>
internal sealed unsafe class ExamineItemLevel : SimpleTweak
{
    private const string AddonName = "CharacterInspect";

    public ExamineItemLevel(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@ExamineItemLevel";

    public override string Name => "Item Level in Examine";

    public override string Description =>
        "Calculates the item level of other players when examining them. " +
        "A red value means the player is wearing an item that scales to their level and it is showing the max level.";

    public override bool HasSettings => true;

    protected override void OnEnable() => OnAddon(AddonEvent.PreDraw, AddonName, OnPreDraw);

    protected override void OnDisable()
    {
        var addon = (AddonCharacterInspect*)GetAddon(AddonName);
        if (addon is null)
            return;

        var previewComponent = addon->PreviewController.Component;
        if (previewComponent is null)
            return;

        var textNode = FindNode<AtkTextNode>(&previewComponent->UldManager, SimpleTweaksNodeIds.Get("ExamineItemLevel"));
        if (textNode is not null)
            textNode->ToggleVisibility(false);

        var iconNode = FindNode<AtkImageNode>(&previewComponent->UldManager, SimpleTweaksNodeIds.Get("ExamineItemLevelIcon"));
        if (iconNode is not null)
            iconNode->ToggleVisibility(false);
    }

    public override void DrawSettings()
    {
        var showIcon = GetBool("ShowItemLevelIcon", true);
        if (!ImGui.Checkbox("Show Item Level Icon##examineItemLevelIcon", ref showIcon))
            return;

        SetValue("ShowItemLevelIcon", showIcon);
        SaveConfig();
    }

    private void OnPreDraw(AddonEvent eventType, AddonArgs args)
    {
        var examineWindow = (AddonCharacterInspect*)args.Addon.Address;
        if (examineWindow is null)
            return;

        var previewComponent = examineWindow->PreviewController.Component;
        if (previewComponent is null)
            return;

        var compInfo = (AtkUldComponentInfo*)previewComponent->UldManager.Objects;
        if (compInfo is null || compInfo->ComponentType != ComponentType.Preview)
            return;

        var errorNode = previewComponent->GetTextNodeById(2);
        var inspect = &UIState.Instance()->Inspect;
        var visible = !(inspect->IsInspectRequested
                        || inspect->EntityId == 0xE000000
                        || errorNode is null
                        || errorNode->IsVisible());

        var levelText = inspect->AverageItemLevel.ToString("0000", CultureInfo.InvariantCulture);
        var textNodeId = SimpleTweaksNodeIds.Get("ExamineItemLevel");
        var textNode = FindNode<AtkTextNode>(&previewComponent->UldManager, textNodeId);
        if (textNode is null && visible)
        {
            textNode = SimpleTweaksUi.MakeTextNode(textNodeId);
            if (textNode is not null)
            {
                textNode->FontSize = 16;
                textNode->AlignmentFontType = 37;
                textNode->CharSpacing = 0;
                textNode->LineSpacing = 24;
                textNode->Height = 24;
                textNode->Width = 80;
                textNode->NodeFlags |= NodeFlags.Visible;
                textNode->Y = 0;
                textNode->X = 92;
                textNode->DrawFlags |= 0x1;
                textNode->TextColor = new ByteColor { R = 0x45, G = 0xB2, B = 0xAE, A = 0xFF };
                textNode->NodeText.SetString(levelText);
                SimpleTweaksUi.LinkNodeAtEnd(&textNode->AtkResNode, (AtkComponentBase*)previewComponent);
            }
        }

        if (textNode is not null)
        {
            textNode->TextColor = new ByteColor { R = 0x45, G = 0xB2, B = 0xAE, A = 0xFF };
            textNode->NodeText.SetString(levelText);
            textNode->ToggleVisibility(visible);
        }

        var iconNodeId = SimpleTweaksNodeIds.Get("ExamineItemLevelIcon");
        var iconNode = FindNode<AtkImageNode>(&previewComponent->UldManager, iconNodeId);
        var showIcon = GetBool("ShowItemLevelIcon", true);
        if (iconNode is null && showIcon && visible && textNode is not null)
        {
            iconNode = SimpleTweaksUi.MakeImageNode(iconNodeId, new SimpleTweaksUi.PartInfo(176, 138, 24, 24));
            if (iconNode is not null)
            {
                iconNode->Height = 24;
                iconNode->Width = 24;
                iconNode->X = textNode->AtkResNode.X + 2;
                iconNode->Y = textNode->AtkResNode.Y + 3;
                iconNode->NodeFlags |= NodeFlags.Visible;
                iconNode->DrawFlags |= 0x1;
                iconNode->LoadTexture("ui/uld/Character.tex");
                SimpleTweaksUi.LinkNodeAtEnd(&iconNode->AtkResNode, (AtkComponentBase*)previewComponent);
            }
        }

        if (iconNode is not null)
            iconNode->ToggleVisibility(showIcon && visible);
    }

    private static T* FindNode<T>(AtkUldManager* manager, uint nodeId)
        where T : unmanaged
    {
        if (manager is null || manager->NodeList is null)
            return null;

        for (var i = 0; i < manager->NodeListCount; i++)
        {
            var node = manager->NodeList[i];
            if (node is not null && node->NodeId == nodeId)
                return (T*)node;
        }

        return null;
    }
}

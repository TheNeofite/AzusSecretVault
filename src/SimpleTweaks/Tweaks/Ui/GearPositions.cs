using AzusSecretVault.Core;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Repositions the equipment slots of the character and inspect windows.</summary>
internal sealed unsafe class GearPositions : SimpleTweak
{
    public GearPositions(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@GearPositions";

    public override string Name => "Adjust Equipment Positions";

    public override string Description =>
        "Repositions equipment positions in the character menu and inspect window to improve their appearance.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        OnAddon(AddonEvent.PostSetup, "CharacterInspect", OnInspectSetup);
        OnAddon(AddonEvent.PostSetup, "Character", OnCharacterSetup);
    }

    protected override void OnDisable()
    {
    }

    public override void DrawSettings()
    {
        var soulstoneAboveOffhand = GetBool("SoulstoneAboveOffhand", true);
        if (Dalamud.Bindings.ImGui.ImGui.Checkbox("Soulstone Above Offhand##gearPositionsSoulstone", ref soulstoneAboveOffhand))
        {
            SetValue("SoulstoneAboveOffhand", soulstoneAboveOffhand);
            SaveConfig();
        }
    }

    private void OnInspectSetup(AddonEvent eventType, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (GetBool("SoulstoneAboveOffhand", true))
        {
            MoveNode(addon, 54, 262, -119);
            MoveNode(addon, 68, 262, -119);
        }
        else
        {
            ShiftUp(addon, 43, 262, -119, 49, 50, 51, 52, 53, 54);
            ShiftUp(addon, 57, 262, -119, 63, 64, 65, 66, 67, 68);
        }
    }

    private void OnCharacterSetup(AddonEvent eventType, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (GetBool("SoulstoneAboveOffhand", true))
        {
            MoveNode(addon, 61, 262, -1);
            MoveNode(addon, 46, 262, 0);
            MoveNode(addon, 32, 280, 25);
        }
        else
        {
            ShiftUp(addon, 50, 262, -1, 56, 57, 58, 59, 60, 61);
            ShiftUp(addon, 35, 262, 0, 41, 42, 43, 44, 45, 46);
            ShiftUp(addon, 21, 280, 25, 27, 28, 29, 30, 31, 32);
        }
    }

    private static void ShiftUp(AtkUnitBase* addon, uint firstNodeId, float firstNodeX, float firstNodeY, params uint[] moveNodes)
    {
        if (addon is null)
            return;

        var firstNode = addon->GetNodeById(firstNodeId);
        if (firstNode is null)
            return;

        var positions = new (nint Node, float X, float Y)[moveNodes.Length];
        var previous = firstNode;
        for (var i = 0; i < positions.Length; i++)
        {
            var node = addon->GetNodeById(moveNodes[i]);
            if (node is null)
                return;

            positions[i] = ((nint)node, previous->X, previous->Y);
            previous = node;
        }

        firstNode->SetPositionFloat(firstNodeX, firstNodeY);
        foreach (var (node, x, y) in positions)
            ((AtkResNode*)node)->SetPositionFloat(x, y);
    }

    private static void MoveNode(AtkUnitBase* addon, uint nodeId, float x, float y)
    {
        if (addon is null)
            return;

        var node = addon->GetNodeById(nodeId);
        if (node is null)
            return;

        node->SetPositionFloat(x, y);
    }
}

using AzusSecretVault.Core;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Hides the community finder buttons from the social windows.</summary>
internal sealed unsafe class RemoveCommunityFinder : SimpleTweak
{
    private static readonly string[] AddonNames =
    [
        "Social",
        "FreeCompany",
        "LinkShell",
        "CrossWorldLinkshell",
        "CircleFinder",
        "CircleList",
        "CircleBook",
        "ContactList",
        "PvPTeam",
    ];

    public RemoveCommunityFinder(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@RemoveCommunityFinder";

    public override string Name => "Remove Community Finder";

    public override string Description => "Hide the community finder buttons from social windows.";

    protected override void OnEnable()
    {
        foreach (var addonName in AddonNames)
            OnAddon(AddonEvent.PostSetup, addonName, OnAddonSetup);
    }

    protected override void OnDisable()
    {
    }

    private static void OnAddonSetup(AddonEvent eventType, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon is null || addon->RootNode is null)
            return;

        var node = addon->RootNode->ChildNode;
        if (node is null)
            return;

        while (node->PrevSiblingNode is not null)
            node = node->PrevSiblingNode;

        node->ToggleVisibility(false);
    }
}

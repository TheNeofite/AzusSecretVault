using AzusSecretVault.Core;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Focuses the item search field when the market board window opens.</summary>
internal sealed unsafe class AutoFocusMarketboardSearch : SimpleTweak
{
    public AutoFocusMarketboardSearch(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@AutoFocusMarketboardSearch";

    public override string Name => "Auto Focus Market Board Item Search";

    public override string Description => "Automatically focus the item search when opening the market board.";

    protected override void OnEnable() => OnAddon(AddonEvent.PostSetup, "ItemSearch", OnAddonSetup);

    protected override void OnDisable()
    {
    }

    private static void OnAddonSetup(AddonEvent eventType, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon is null)
            return;

        if (addon->CollisionNodeList is null)
            addon->UpdateCollisionNodeList(false);

        if (addon->CollisionNodeList is null || addon->CollisionNodeListCount < 12)
            return;

        addon->SetFocusNode(addon->CollisionNodeList[11]);
    }
}

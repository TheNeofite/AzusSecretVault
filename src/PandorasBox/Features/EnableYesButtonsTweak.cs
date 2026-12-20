using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.UI;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Enables a Yes button that is waiting for its confirmation checkbox.</summary>
internal sealed unsafe class EnableYesButtonsTweak : TweakDefinition
{
    public const string FeatureId = "EnableYesButtons";

    public EnableYesButtonsTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Automatically Enabled Yes Buttons";

    public override string Description =>
        "Sets the Yes button on Yes/No prompts to automatically be enabled if normally a checkbox needed checked.";

    protected override void OnEnable()
    {
        Track(Context.SubscribeAddonEvent(AddonEvent.PostSetup, "SelectYesno", OnSelectYesnoSetup));
    }

    protected override void OnDisable()
    {
    }

    private void OnSelectYesnoSetup(AddonEvent type, AddonArgs args)
    {
        var addon = (AddonSelectYesno*)args.Addon.Address;
        if (addon is null || addon->YesButton is null)
            return;

        EnableYes(addon);
    }

    // Turns on a Yes button that is waiting for its checkbox, hides the checkbox and moves focus to Yes.
    private static void EnableYes(AddonSelectYesno* addon)
    {
        if (addon->YesButton->IsEnabled)
            return;

        addon->YesButton->AtkComponentBase.SetEnabledState(true);
        var checkbox = addon->AtkUnitBase.GetNodeById(13);
        if (checkbox != null)
            checkbox->ToggleVisibility(false);
        addon->AtkUnitBase.SetFocusNode(addon->YesButton->AtkComponentBase.AtkResNode);
    }
}

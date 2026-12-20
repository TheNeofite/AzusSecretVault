using AzusSecretVault.Core;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using Dalamud.Utility;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Hides the experience bar while the character is at the maximum level.</summary>
internal sealed unsafe class HideExperienceBar : SimpleTweak
{
    private int _tick;

    public HideExperienceBar(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@HideExperienceBar";

    public override string Name => "Hide Experience Bar at Max Level";

    public override string Description => "Hides the experience bar when at max level.";

    /// <summary>
    /// Whether this tweak is currently running. Exp Percentage uses it to leave the "-/-" text
    /// untouched, exactly like the original's cross-tweak check.
    /// </summary>
    public static bool IsActive { get; private set; }

    protected override void OnEnable()
    {
        IsActive = true;
        OnAddon(AddonEvent.PostRequestedUpdate, "_Exp", OnExpUpdate);
        OnFramework(OnFrameworkUpdate);
        UpdateExp(GetAddon("_Exp"));
    }

    protected override void OnDisable()
    {
        IsActive = false;
        SetExperienceBarVisible(true);
    }

    private void OnFrameworkUpdate()
    {
        if (++_tick < 300)
            return;

        _tick = 0;
        UpdateExp(GetAddon("_Exp"));
    }

    private static void OnExpUpdate(AddonEvent eventType, AddonArgs args)
        => UpdateExp((AtkUnitBase*)args.Addon.Address);

    private static void UpdateExp(AtkUnitBase* addonExp)
    {
        if (addonExp is null)
            return;

        var node = addonExp->GetTextNodeById(4);
        if (node is null)
            return;

        SetExperienceBarVisible(!node->NodeText.AsReadOnlySeString().ExtractText().Contains("-/-", System.StringComparison.Ordinal));
    }

    private static void SetExperienceBarVisible(bool visible)
    {
        var expAddon = GetAddon("_Exp");
        if (expAddon is null)
            return;

        expAddon->IsVisible = visible;
    }
}

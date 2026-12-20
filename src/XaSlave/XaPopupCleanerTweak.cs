using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.XaSlave;

/// <summary>
/// Closes the game's informational popups (achievement, recommendation, play guide, how-to,
/// web launcher and licence viewer) as soon as they are drawn. Port of the XA Slave popup
/// cleaner.
/// </summary>
internal sealed unsafe class XaPopupCleanerTweak : XaTweak
{
    public const string FeatureId = "AutoHideUnnecessaryPopups";

    private static readonly string[] BaseAddonNames =
    [
        "_NotificationCircleBook",
        "AchievementInfo",
        "RecommendList",
        "PlayGuide",
        "HowTo",
        "WebLauncher",
        "LicenseViewer",
    ];

    private static readonly string[] AddonNamesWithHowToNotice =
    [
        .. BaseAddonNames,
        "HowToNotice",
    ];

    private readonly List<IDisposable> _subscriptions = [];

    public XaPopupCleanerTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Hide Unnecessary Popups";

    public override string Description =>
        "Closes informational popups such as achievements, recommendations, play guide and how-to notices.";

    public override bool HasSettings => true;

    protected override void OnEnable() => Register();

    protected override void OnDisable() => Unregister();

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 260f))
        {
            var hideHowTo = GetBool("HideHowToNotice", false);
            if (Widgets.ToggleRow("Also hide the How-To notice", null, ref hideHowTo))
            {
                SetValue("HideHowToNotice", hideHowTo);
                SaveConfig();

                Unregister();
                Register();
            }
        }
    }

    private void Register()
    {
        var names = GetBool("HideHowToNotice", false) ? AddonNamesWithHowToNotice : BaseAddonNames;
        foreach (var name in names)
        {
            _subscriptions.Add(Context.SubscribeAddonEvent(AddonEvent.PreDraw, name, OnAddon));
        }
    }

    private void Unregister()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
        _subscriptions.Clear();
    }

    private void OnAddon(AddonEvent type, AddonArgs args)
    {
        if (args.Addon.IsNull)
            return;

        try
        {
            var addon = (AtkUnitBase*)args.Addon.Address;
            if (addon is null || addon->RootNode is null)
                return;

            addon->RootNode->ToggleVisibility(false);
            addon->Close(false);
            addon->FireCloseCallback();
        }
#pragma warning disable CA1031 // A failing popup must never break the addon lifecycle callback.
        catch (Exception ex)
        {
            Context.PluginLog.Warning(ex, $"{Id}: failed while closing an addon.");
        }
#pragma warning restore CA1031
    }
}

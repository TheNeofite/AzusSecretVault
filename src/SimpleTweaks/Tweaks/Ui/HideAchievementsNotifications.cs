using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Config;
using Newtonsoft.Json.Linq;
using System.Numerics;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Hides the login and zone-in notifications for achievements nearing completion.</summary>
internal sealed unsafe class HideAchievementsNotifications : SimpleTweak
{
    public HideAchievementsNotifications(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@HideAchievementsNotifications";

    public override string Name => "Hide Achievements Nearing Completion Notifications";

    public override string Description =>
        "Completely hides the login/zone-in notification for achievements nearing completion.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        OnAddon(AddonEvent.PreShow, "_NotificationAchieveLogIn", OnPreShow);
        OnAddon(AddonEvent.PreShow, "_NotificationAchieveZoneIn", OnPreShow);
    }

    protected override void OnDisable()
    {
    }

    public override void DrawSettings()
    {
        var hideLogIn = GetBool("HideLogIn", true);
        if (ImGui.Checkbox("Hide the login notification.##hideAchievementLogin", ref hideLogIn))
        {
            SetValue("HideLogIn", hideLogIn);
            SaveConfig();
        }

        var hideZoneIn = GetBool("HideZoneIn", true);
        if (ImGui.Checkbox("Hide the zone-in notification.##hideAchievementZoneIn", ref hideZoneIn))
        {
            SetValue("HideZoneIn", hideZoneIn);
            SaveConfig();
        }

        // The game's own login-notification option has to stay enabled for the notification
        // to be hidden completely.
        if (Context.GameConfig is { } gameConfig
            && gameConfig.TryGet(UiConfigOption.AchievementAppealLoginDisp, out bool achievementLoginDisplay)
            && !achievementLoginDisplay)
        {
            ImGui.Indent();
            ImGui.Indent();
            ImGui.TextColored(
                new Vector4(1f, 0.65f, 0.15f, 1f),
                "The game option 'Display achievements nearing completion as login notification' " +
                "should be enabled to completely hide the on-login achievement recommendations.");
            if (ImGui.Button("Enable It##enableAchievementLoginNotification"))
                gameConfig.Set(UiConfigOption.AchievementAppealLoginDisp, true);
            ImGui.Unindent();
            ImGui.Unindent();
        }
    }

    private void OnPreShow(AddonEvent eventType, AddonArgs args)
    {
        var hide = args.AddonName switch
        {
            "_NotificationAchieveLogIn" => GetBool("HideLogIn", true),
            "_NotificationAchieveZoneIn" => GetBool("HideZoneIn", true),
            _ => false,
        };

        if (hide)
            args.PreventOriginal();
    }
}

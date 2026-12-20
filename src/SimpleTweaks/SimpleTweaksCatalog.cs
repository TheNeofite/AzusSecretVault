using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Builds every ported Simple Tweaks option with its isolated settings object.</summary>
internal static class SimpleTweaksCatalog
{
    public static IEnumerable<TweakDefinition> Create(ModuleContext context, JObject settings)
    {
        yield return new RemoveCommunityFinder(context, Feature(settings, "UiAdjustments@RemoveCommunityFinder"));
        yield return new AutoFocusMarketboardSearch(context, Feature(settings, "UiAdjustments@AutoFocusMarketboardSearch"));
        yield return new GearPositions(context, Feature(settings, "UiAdjustments@GearPositions"));
        yield return new HideExperienceBar(context, Feature(settings, "UiAdjustments@HideExperienceBar"));
        yield return new BuffListVerticalGrowth(context, Feature(settings, "UiAdjustments@BuffListVerticalGrowth"));
        yield return new HouseLotteryTimer(context, Feature(settings, "UiAdjustments@HouseLotteryTimer"));
        yield return new HideAchievementsNotifications(context, Feature(settings, "UiAdjustments@HideAchievementsNotifications"));
        yield return new HideUnwantedBanner(context, Feature(settings, "UiAdjustments@HideUnwantedBanner"));
        yield return new TimerOnDutyWaiting(context, Feature(settings, "UiAdjustments@TimerOnDutyWaiting"));
        yield return new HideJobGauge(context, Feature(settings, "UiAdjustments@HideJobGauge"));
        yield return new ExamineItemLevel(context, Feature(settings, "UiAdjustments@ExamineItemLevel"));
        yield return new NoSellList(context, Feature(settings, "NoSellList"));
        yield return new DutyTimer(context, Feature(settings, "DutyTimer"));
        yield return new DisableTitleScreenMovie(context, Feature(settings, "DisableTitleScreenMovie"));
        yield return new ExitGame(context, Feature(settings, "ExitGame"));
        yield return new DisableCameraCulling(context, Feature(settings, "DisableCameraCulling"));
        yield return new AutoOpenCommendWindow(context, Feature(settings, "AutoOpenCommendWindow"));
        yield return new EquipJobCommand(context, Feature(settings, "EquipJobCommand"));
        yield return new CombatMovementControl(context, Feature(settings, "CombatMovementControl"));
        yield return new RefreshMarketPrices(context, Feature(settings, "RefreshMarketPrices"));
        yield return new TryOnCorrectItem(context, Feature(settings, "TryOnCorrectItem"));
        yield return new TrackOutfits(context, Feature(settings, "TooltipTweaks@TrackOutfits"));
        yield return new ClickableLinks(context, Feature(settings, "ChatTweaks@ClickableLinks"));
        yield return new StickyChat(context, Feature(settings, "ChatTweaks@StickyChat"));
        // Temporarily left out while the VanillaPlus chat lock button is tested; the tweak is kept.
        // yield return new DisableChatMovement(context, Feature(settings, "ChatTweaks@DisableChatMovement"));
        yield return new DisableChatAutoscroll(context, Feature(settings, "ChatTweaks@DisableChatAutoscroll"));
        yield return new CustomTimestampFormat(context, Feature(settings, "ChatTweaks@CustomTimestampFormat"));
        yield return new ChatNameColours(context, Feature(settings, "ChatTweaks@ChatNameColours"));
        yield return new ImprovedSentMessageHistory(context, Feature(settings, "ImprovedSentMessageHistory"));
        yield return new AlwaysYes(context, Feature(settings, "UiAdjustments@AlwaysYes"));
        yield return new DisableClickTargeting(context, Feature(settings, "DisableClickTargeting"));
        yield return new ExpPercentage(context, Feature(settings, "UiAdjustments@ExpPercentage"));
        yield return new TargetHP(context, Feature(settings, "UiAdjustments@TargetHP"));
        yield return new NotificationToastAdjustments(context, Feature(settings, "UiAdjustments@NotificationToastAdjustments"));
        yield return new AddNumberSeparators(context, Feature(settings, "UiAdjustments@AddNumberSeparators"));
        yield return new CastBarAdjustments(context, Feature(settings, "UiAdjustments@CastBarAdjustments"));
        yield return new ImprovedCraftingLog(context, Feature(settings, SimpleTweaksSettingsImporter.ImprovedCraftingLogKey));
    }

    /// <summary>
    /// Returns the persisted settings object of one tweak, creating it when necessary. This is
    /// the same shape that <see cref="Tweaks.TweaksModuleBase"/> uses for its own options.
    /// </summary>
    private static JObject Feature(JObject settings, string tweakId)
    {
        if (settings["Features"] is not JObject features)
        {
            features = new JObject();
            settings["Features"] = features;
        }

        if (features[tweakId] is not JObject config)
        {
            config = new JObject();
            features[tweakId] = config;
        }

        return config;
    }
}

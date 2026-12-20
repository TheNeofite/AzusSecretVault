using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace AzusSecretVault.ReActionEx;

/// <summary>Builds the ported ReActionEX options with their isolated settings objects.</summary>
internal static class ReActionExCatalog
{
    public static IEnumerable<TweakDefinition> Create(ModuleContext context, ReActionExCore core, JObject settings)
    {
        yield return new ReActionEnhancedAutoFaceTargetTweak(context, core, Feature(settings, ReActionEnhancedAutoFaceTargetTweak.FeatureId));
        yield return new ReActionExDecombosTweak(context, core, Feature(settings, ReActionExDecombosTweak.FeatureId));
        yield return new ReActionExAutoCastCancelTweak(context, core, Feature(settings, ReActionExAutoCastCancelTweak.FeatureId));
        yield return new ReActionExAutoDismountTweak(context, core, Feature(settings, ReActionExAutoDismountTweak.FeatureId));
        yield return new ReActionExAutoTargetTweak(context, core, Feature(settings, ReActionExAutoTargetTweak.FeatureId));
        yield return new ReActionExCameraRelativeActionsTweak(context, core, Feature(settings, ReActionExCameraRelativeActionsTweak.FeatureId));
        yield return new ReActionExFrameAlignmentTweak(context, core, Feature(settings, ReActionExFrameAlignmentTweak.FeatureId));
        yield return new ReActionExAutoFocusTargetTweak(context, core, Feature(settings, ReActionExAutoFocusTargetTweak.FeatureId));
        yield return new ReActionExAutoRefocusTargetTweak(context, core, Feature(settings, ReActionExAutoRefocusTargetTweak.FeatureId));
        yield return new ReActionExActionStacksTweak(context, core, Feature(settings, ReActionExActionStacksTweak.FeatureId));
        yield return new ReActionExQueueAdjustmentsTweak(context, core, Feature(settings, ReActionExQueueAdjustmentsTweak.FeatureId));
        yield return new ReActionExSpellAutoAttacksTweak(context, core, Feature(settings, ReActionExSpellAutoAttacksTweak.FeatureId));
        yield return new ReActionExQueueMoreTweak(context, core, Feature(settings, ReActionExQueueMoreTweak.FeatureId));
        yield return new ReActionExGroundTargetTweak(context, core, Feature(settings, ReActionExGroundTargetTweak.FeatureId));
        yield return new ReActionExTurboHotbarsTweak(context, core, Feature(settings, ReActionExTurboHotbarsTweak.FeatureId));
        yield return new ReActionExPlayerNamesTweak(context, core, Feature(settings, ReActionExPlayerNamesTweak.FeatureId));
        yield return new ReActionExMacroQueueTweak(context, core, Feature(settings, ReActionExMacroQueueTweak.FeatureId));
        yield return new ReActionExFractionalityTweak(context, core, Feature(settings, ReActionExFractionalityTweak.FeatureId));
        yield return new ReActionExUnassignableActionsTweak(context, core, Feature(settings, ReActionExUnassignableActionsTweak.FeatureId));
    }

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

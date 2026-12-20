using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace AzusSecretVault.XaSlave;

/// <summary>Builds the ported XA Slave options with their isolated settings objects.</summary>
internal static class XaSlaveCatalog
{
    public static IEnumerable<TweakDefinition> Create(ModuleContext context, JObject settings)
    {
        yield return new XaPopupCleanerTweak(context, Feature(settings, XaPopupCleanerTweak.FeatureId));
        yield return new XaPeepTweak(context, Feature(settings, XaPeepTweak.FeatureId));
        yield return new XaArShipBailoutTweak(context, Feature(settings, XaArShipBailoutTweak.FeatureId));
        yield return new XaArStartupRecoveryTweak(context, Feature(settings, XaArStartupRecoveryTweak.FeatureId));
        yield return new XaDozeSitAnywhereTweak(context, Feature(settings, XaDozeSitAnywhereTweak.FeatureId));
        yield return new XaSkipCutscenesTweak(context, Feature(settings, XaSkipCutscenesTweak.FeatureId));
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

using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace AzusSecretVault.Viwi;

/// <summary>Builds the ported VIWI options with their isolated settings objects.</summary>
internal static class ViwiCatalog
{
    public static IEnumerable<TweakDefinition> Create(ModuleContext context, JObject settings)
    {
        yield return new ViwiAutoLoginTweak(context, Feature(settings, ViwiAutoLoginTweak.FeatureId));
        yield return new ViwiWorkshoppaShopTweak(context, Feature(settings, ViwiWorkshoppaShopTweak.FeatureId));
        yield return new Workshoppa.WorkshoppaCraftTweak(context, Feature(settings, Workshoppa.WorkshoppaCraftTweak.FeatureId));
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

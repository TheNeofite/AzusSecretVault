using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>Builds every ported Bundle of Tweaks option with its isolated settings object.</summary>
internal static class BundleOfTweaksCatalog
{
    /// <summary>The upstream class names of the options this module hosts.</summary>
    public static readonly string[] HostedFeatureIds =
    [
        AntiAfkTweak.FeatureId,
        AutoMergeTweak.FeatureId,
        FasterNpcRepairAllTweak.FeatureId,
        RetrieveMateriaTweak.FeatureId,
        SniperNoSnipingTweak.FeatureId,
        TimezoneTranslatorTweak.FeatureId,
        WondrousTailsClickToOpenTweak.FeatureId,
    ];

    public static bool IsHosted(string id) => Array.IndexOf(HostedFeatureIds, id) >= 0;

    public static IEnumerable<TweakDefinition> Create(ModuleContext context, JObject settings)
    {
        yield return new AntiAfkTweak(context, Feature(settings, AntiAfkTweak.FeatureId));
        yield return new AutoMergeTweak(context, Feature(settings, AutoMergeTweak.FeatureId));
        yield return new FasterNpcRepairAllTweak(context, Feature(settings, FasterNpcRepairAllTweak.FeatureId));
        yield return new RetrieveMateriaTweak(context, Feature(settings, RetrieveMateriaTweak.FeatureId));
        yield return new SniperNoSnipingTweak(context, Feature(settings, SniperNoSnipingTweak.FeatureId));
        yield return new TimezoneTranslatorTweak(context, Feature(settings, TimezoneTranslatorTweak.FeatureId));
        yield return new WondrousTailsClickToOpenTweak(context, Feature(settings, WondrousTailsClickToOpenTweak.FeatureId));

        // Vault addition, not an upstream option: it is not part of HostedFeatureIds, so the
        // original Automaton configuration never maps onto it.
        yield return new CrystalStockTweak(context, Feature(settings, CrystalStockTweak.FeatureId));
    }

    /// <summary>
    /// Returns the persisted settings object of one tweak, creating it when necessary. This is
    /// the same shape that <see cref="TweaksModuleBase"/> uses for its own options.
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

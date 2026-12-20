using AzusSecretVault.Core;
using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// Imports the enabled Bundle of Tweaks options from the original <c>ezAutomaton.yaml</c>
/// exactly once. The import is retried if the vault settings cannot be saved.
/// </summary>
internal static class BundleOfTweaksSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;

    public static void ImportOnce(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return;

        var config = CbtConfigFile.TryLoad(context, out _);
        if (config is null)
            return;

        if (context.Settings["Features"] is not JObject features)
        {
            features = new JObject();
            context.Settings["Features"] = features;
        }

        var imported = false;
        foreach (var id in config.EnabledTweaks)
        {
            if (!BundleOfTweaksCatalog.IsHosted(id))
                continue;

            if (features[id] is not JObject feature)
            {
                feature = new JObject();
                features[id] = feature;
            }

            feature["Enabled"] = true;
            imported = true;
        }

        if (!imported)
            return;

        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
            context.Configuration.SettingsMigrationVersion = 0;
    }
}

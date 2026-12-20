using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;

namespace AzusSecretVault.XaSlave;

/// <summary>
/// Imports the enabled XA Slave options from the original <c>XASlave.json</c> exactly once.
/// The import is retried if the vault settings cannot be saved.
/// </summary>
internal static class XaSlaveSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;
    public const int PeepSettingsMigrationVersion = 2;

    /// <summary>
    /// Runs the one-time imports. The original settings migration runs first; the XA Peep
    /// migration follows in the same call and only fills values that are still missing, so a
    /// later migration never overwrites changes made in the vault.
    /// </summary>
    public static void ImportOnce(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Configuration.SettingsMigrationVersion < OriginalSettingsMigrationVersion)
            ImportOriginal(context);

        if (context.Configuration.SettingsMigrationVersion == OriginalSettingsMigrationVersion)
            ImportPeep(context);
    }

    private static void ImportOriginal(ModuleContext context)
    {
        if (!TryLoadOriginal(context, out var original))
            return;

        if (context.Settings["Features"] is not JObject features)
        {
            features = new JObject();
            context.Settings["Features"] = features;
        }

        var imported = false;
        imported |= ImportToggle(features, original, "AutoHideUnnecessaryPopupsEnabled", XaPopupCleanerTweak.FeatureId, "Enabled");
        imported |= ImportToggle(features, original, "AutoHideUnnecessaryPopupsHideHowToNoticeEnabled", XaPopupCleanerTweak.FeatureId, "HideHowToNotice");
        imported |= ImportToggle(features, original, "XAPeepEnabled", XaPeepTweak.FeatureId, "Enabled");
        imported |= ImportToggle(features, original, "ArShipExplorationBailoutEnabled", XaArShipBailoutTweak.FeatureId, "Enabled");
        imported |= ImportToggle(features, original, "ArStartupRecoveryEnabled", XaArStartupRecoveryTweak.FeatureId, "Enabled");
        imported |= ImportInt(features, original, "ArShipExplorationBailoutSeconds", XaArShipBailoutTweak.FeatureId, "Seconds");
        imported |= ImportToggle(features, original, "DozeSitAnywhereEnabled", XaDozeSitAnywhereTweak.FeatureId, "Enabled");

        imported |= ImportBool(features, original, "AutoSkipCutscenesEnabled", XaSkipCutscenesTweak.FeatureId, "Enabled");
        imported |= ImportBool(features, original, "AutoSkipCutscenesSkipNormalCutscenes", XaSkipCutscenesTweak.FeatureId, "SkipNormalCutscenes");
        imported |= ImportBool(features, original, "AutoSkipCutscenesSkipMsqRoulette", XaSkipCutscenesTweak.FeatureId, "SkipMSQRoulette");
        imported |= ImportBool(features, original, "AutoSkipCutscenesSkipMassivePc", XaSkipCutscenesTweak.FeatureId, "SkipMassivePC");
        imported |= ImportBool(features, original, "AutoSkipCutscenesSkipGoldSaucer", XaSkipCutscenesTweak.FeatureId, "SkipGoldSaucer");
        imported |= ImportBool(features, original, "AutoSkipCutscenesSkipCustomTalk", XaSkipCutscenesTweak.FeatureId, "SkipCustomTalk");
        imported |= ImportBool(features, original, "AutoSkipCutscenesSkipOceanFishing", XaSkipCutscenesTweak.FeatureId, "SkipOceanFishing");
        imported |= ImportBool(features, original, "AutoSkipCutscenesSkipCrystallineConflict", XaSkipCutscenesTweak.FeatureId, "SkipCrystallineConflict");
        imported |= ImportBool(features, original, "AutoSkipCutscenesSkipInn", XaSkipCutscenesTweak.FeatureId, "SkipInn");
        imported |= ImportBool(features, original, "AutoSkipCutscenesFeedingChocoboEnabled", XaSkipCutscenesTweak.FeatureId, "SkipFeedBuddy");
        imported |= ImportBool(features, original, "AutoSkipCutscenesExemptPraetorium", XaSkipCutscenesTweak.FeatureId, "ExemptPrae");
        imported |= ImportBool(features, original, "AutoSkipCutscenesExemptCastrum", XaSkipCutscenesTweak.FeatureId, "ExemptCastrum");
        imported |= ImportBool(features, original, "AutoSkipCutscenesExemptPortaDecumana", XaSkipCutscenesTweak.FeatureId, "ExemptPorta");
        imported |= ImportBool(features, original, "AutoSkipCutscenesGoldSaucerChocoboRacing", XaSkipCutscenesTweak.FeatureId, "ExemptChocoboRace");
        imported |= ImportBool(features, original, "AutoSkipCutscenesGoldSaucerLordOfVerminion", XaSkipCutscenesTweak.FeatureId, "ExemptVerminion");
        imported |= ImportBool(features, original, "AutoSkipCutscenesGoldSaucerTripleTriad", XaSkipCutscenesTweak.FeatureId, "ExemptTripleTriad");
        imported |= ImportBool(features, original, "AutoSkipCutscenesGoldSaucerBlunderville", XaSkipCutscenesTweak.FeatureId, "ExemptFallGuys");
        imported |= ImportBool(features, original, "AutoSkipCutscenesGoldSaucerAirForceOne", XaSkipCutscenesTweak.FeatureId, "ExemptAirForceOne");
        imported |= ImportBool(features, original, "AutoSkipCutscenesGoldSaucerMahjong", XaSkipCutscenesTweak.FeatureId, "ExemptMahjong");

        if (!imported)
            return;

        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (!context.SaveSettings())
            context.Configuration.SettingsMigrationVersion = 0;
    }

    private static bool TryLoadOriginal(ModuleContext context, out JObject original)
    {
        original = null!;

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
            return false;

        var path = Path.Combine(configDirectory, "XASlave.json");
        if (!File.Exists(path))
            return false;

        try
        {
            original = JObject.Parse(File.ReadAllText(path));
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            context.PluginLog.Error(ex, $"The original XA Slave settings at '{path}' could not be imported.");
            return false;
        }
    }

    /// <summary>
    /// Imports the XA Peep window, overlay and sound settings that the first migration did not
    /// carry over. Existing vault values always win.
    /// </summary>
    private static void ImportPeep(ModuleContext context)
    {
        if (!TryLoadOriginal(context, out var original))
            return;

        if (context.Settings["Features"] is not JObject features)
        {
            features = new JObject();
            context.Settings["Features"] = features;
        }

        if (features[XaPeepTweak.FeatureId] is not JObject feature)
        {
            feature = new JObject();
            features[XaPeepTweak.FeatureId] = feature;
        }

        ImportMissingBool(feature, original, "XAPeepLogParty", "LogParty");
        ImportMissingBool(feature, original, "XAPeepLogAlliance", "LogAlliance");
        ImportMissingBool(feature, original, "XAPeepLogInCombat", "LogInCombat");
        ImportMissingBool(feature, original, "XAPeepLogInDuty", "LogInDuty");
        ImportMissingBool(feature, original, "XAPeepShowChatNotification", "ShowChatNotification");
        ImportMissingBool(feature, original, "XAPeepShowCenterNotification", "ShowCenterNotification");
        ImportMissingBool(feature, original, "XAPeepPlaySound", "PlaySound");
        ImportMissingBool(feature, original, "XAPeepDisplayLineWhenTargetingMe", "DisplayLineWhenTargetingMe");
        ImportMissingBool(feature, original, "XAPeepShowTargeterLine", "ShowTargeterLine");
        ImportMissingBool(feature, original, "XAPeepShowTargeterDot", "ShowTargeterDot");
        ImportMissingBool(feature, original, "XAPeepShowTargetersCard", "ShowTargetersCard");
        ImportMissingBool(feature, original, "XAPeepWindowLocked", "WindowLocked");
        ImportMissingBool(feature, original, "XAPeepWindowOpen", "WindowOpen");
        ImportMissingBool(feature, original, "XAPeepAutoOpenWindowOnPluginLoad", "AutoOpenWindow");
        ImportMissingInt(feature, original, "XAPeepSoundEffectId", "SoundEffectId");
        ImportMissingNumber(feature, original, "XAPeepSoundVolume", "SoundVolume");
        ImportMissingNumber(feature, original, "XAPeepTargeterDotSize", "TargeterDotSize");
        ImportMissingColor(feature, original, "XAPeepTargeterLineColor", "TargeterLineColor");
        ImportMissingColor(feature, original, "XAPeepTargeterDotColor", "TargeterDotColor");

        var previousVersion = context.Configuration.SettingsMigrationVersion;
        context.Configuration.SettingsMigrationVersion = PeepSettingsMigrationVersion;
        if (!context.SaveSettings())
            context.Configuration.SettingsMigrationVersion = previousVersion;
    }

    private static bool ImportMissingBool(JObject feature, JObject original, string originalKey, string settingKey)
    {
        if (feature[settingKey] != null || original[originalKey]?.Type != JTokenType.Boolean)
            return false;

        feature[settingKey] = original.Value<bool>(originalKey);
        return true;
    }

    private static bool ImportMissingInt(JObject feature, JObject original, string originalKey, string settingKey)
    {
        if (feature[settingKey] != null || original[originalKey]?.Type != JTokenType.Integer)
            return false;

        feature[settingKey] = original.Value<int>(originalKey);
        return true;
    }

    private static bool ImportMissingNumber(JObject feature, JObject original, string originalKey, string settingKey)
    {
        if (feature[settingKey] != null
            || original[originalKey]?.Type is not (JTokenType.Float or JTokenType.Integer))
        {
            return false;
        }

        feature[settingKey] = original.Value<float>(originalKey);
        return true;
    }

    private static bool ImportMissingColor(JObject feature, JObject original, string originalKey, string settingKey)
    {
        if (feature[settingKey] != null || original[originalKey] is not JObject color)
            return false;

        if (!TryColorComponent(color, "X", out var x)
            || !TryColorComponent(color, "Y", out var y)
            || !TryColorComponent(color, "Z", out var z)
            || !TryColorComponent(color, "W", out var w))
        {
            return false;
        }

        feature[settingKey] = new JArray(x, y, z, w);
        return true;
    }

    private static bool TryColorComponent(JObject color, string name, out float value)
    {
        value = 0f;
        var token = color[name];
        if (token?.Type is not (JTokenType.Float or JTokenType.Integer))
            return false;

        value = token.Value<float>();
        return true;
    }

    private static bool ImportToggle(JObject features, JObject original, string originalKey, string featureId, string settingKey)
    {
        if (original[originalKey]?.Type != JTokenType.Boolean || !original.Value<bool>(originalKey))
            return false;

        if (features[featureId] is not JObject feature)
        {
            feature = new JObject();
            features[featureId] = feature;
        }

        feature[settingKey] = true;
        return true;
    }

    private static bool ImportBool(JObject features, JObject original, string originalKey, string featureId, string settingKey)
    {
        if (original[originalKey]?.Type != JTokenType.Boolean)
            return false;

        if (features[featureId] is not JObject feature)
        {
            feature = new JObject();
            features[featureId] = feature;
        }

        feature[settingKey] = original.Value<bool>(originalKey);
        return true;
    }

    private static bool ImportInt(JObject features, JObject original, string originalKey, string featureId, string settingKey)    {
        if (original[originalKey]?.Type != JTokenType.Integer)
            return false;

        if (features[featureId] is not JObject feature)
        {
            feature = new JObject();
            features[featureId] = feature;
        }

        feature[settingKey] = original.Value<int>(originalKey);
        return true;
    }
}

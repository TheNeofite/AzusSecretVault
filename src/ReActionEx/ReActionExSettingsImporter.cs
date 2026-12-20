using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Linq;

namespace AzusSecretVault.ReActionEx;

/// <summary>
/// Imports the ReActionEX options from the original <c>ReActionEx.json</c> exactly once.
/// Existing vault values are never overwritten, so the import can be extended with new
/// features in a later version. The import is retried if the vault settings cannot be saved.
/// </summary>
internal static class ReActionExSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 2;

    private static readonly (string Original, string Feature, string Target)[] BooleanMappings =
    [
        ("EnableEnhancedAutoFaceTarget", ReActionEnhancedAutoFaceTargetTweak.FeatureId, "Enabled"),
        ("EnableQueuingMore", ReActionExQueueMoreTweak.FeatureId, "Enabled"),
        ("EnableGroundTargetQueuing", ReActionExGroundTargetTweak.FeatureId, "EnableGroundTargetQueuing"),
        ("EnableInstantGroundTarget", ReActionExGroundTargetTweak.FeatureId, "EnableInstantGroundTarget"),
        ("EnableBlockMiscInstantGroundTargets", ReActionExGroundTargetTweak.FeatureId, "EnableBlockMiscInstantGroundTargets"),
        ("EnableFractionality", ReActionExFractionalityTweak.FeatureId, "Enabled"),
        ("EnableUnassignableActions", ReActionExUnassignableActionsTweak.FeatureId, "Enabled"),
        ("EnableAutoCastCancel", ReActionExAutoCastCancelTweak.FeatureId, "Enabled"),
        ("EnableAutoDismount", ReActionExAutoDismountTweak.FeatureId, "Enabled"),
        ("EnableAutoTarget", ReActionExAutoTargetTweak.FeatureId, "Enabled"),
        ("EnableAutoChangeTarget", ReActionExAutoTargetTweak.FeatureId, "EnableAutoChangeTarget"),
        ("IgnoreCamera", ReActionExAutoTargetTweak.FeatureId, "IgnoreCamera"),
        ("EnableCameraRelativeDirectionals", ReActionExCameraRelativeActionsTweak.FeatureId, "EnableCameraRelativeDirectionals"),
        ("EnableCameraRelativeDashes", ReActionExCameraRelativeActionsTweak.FeatureId, "EnableCameraRelativeDashes"),
        ("EnableNormalBackwardDashes", ReActionExCameraRelativeActionsTweak.FeatureId, "EnableNormalBackwardDashes"),
        ("EnableReverseBackwardDashes", ReActionExCameraRelativeActionsTweak.FeatureId, "EnableReverseBackwardDashes"),
        ("EnableFrameAlignment", ReActionExFrameAlignmentTweak.FeatureId, "Enabled"),
        ("EnableAutoFocusTargetOutOfCombat", ReActionExAutoFocusTargetTweak.FeatureId, "EnableAutoFocusTargetOutOfCombat"),
        ("EnableAutoRefocusTarget", ReActionExAutoRefocusTargetTweak.FeatureId, "Enabled"),
        ("EnableQueueAdjustments", ReActionExQueueAdjustmentsTweak.FeatureId, "Enabled"),
        ("EnableRequeuing", ReActionExQueueAdjustmentsTweak.FeatureId, "EnableRequeuing"),
        ("EnableGCDAdjustedQueueThreshold", ReActionExQueueAdjustmentsTweak.FeatureId, "EnableGCDAdjustedQueueThreshold"),
        ("EnableTurboHotbars", ReActionExTurboHotbarsTweak.FeatureId, "Enabled"),
        ("EnableTurboHotbarsOutOfCombat", ReActionExTurboHotbarsTweak.FeatureId, "EnableTurboHotbarsOutOfCombat"),
        ("ToggleTurboMode", ReActionExTurboHotbarsTweak.FeatureId, "ToggleTurboMode"),
        ("EnablePlayerNamesInCommands", ReActionExPlayerNamesTweak.FeatureId, "Enabled"),
        ("EnableMacroQueue", ReActionExMacroQueueTweak.FeatureId, "Enabled"),
        ("EnableSpellAutoAttacks", ReActionExSpellAutoAttacksTweak.FeatureId, "Enabled"),
        ("EnableSpellAutoAttacksOutOfCombat", ReActionExSpellAutoAttacksTweak.FeatureId, "EnableSpellAutoAttacksOutOfCombat"),
        ("EnableDecomboMeditation", ReActionExDecombosTweak.FeatureId, "EnableDecomboMeditation"),
        ("EnableDecomboBunshin", ReActionExDecombosTweak.FeatureId, "EnableDecomboBunshin"),
        ("EnableDecomboWanderersMinuet", ReActionExDecombosTweak.FeatureId, "EnableDecomboWanderersMinuet"),
        ("EnableDecomboLiturgy", ReActionExDecombosTweak.FeatureId, "EnableDecomboLiturgy"),
        ("EnableDecomboEarthlyStar", ReActionExDecombosTweak.FeatureId, "EnableDecomboEarthlyStar"),
        ("EnableDecomboMinorArcana", ReActionExDecombosTweak.FeatureId, "EnableDecomboMinorArcana"),
        ("EnableDecomboGeirskogul", ReActionExDecombosTweak.FeatureId, "EnableDecomboGeirskogul"),
    ];

    private static readonly (string Original, string Feature, string Target)[] IntegerMappings =
    [
        ("TurboHotbarInterval", ReActionExTurboHotbarsTweak.FeatureId, "TurboHotbarInterval"),
        ("InitialTurboHotbarInterval", ReActionExTurboHotbarsTweak.FeatureId, "InitialTurboHotbarInterval"),
        ("AutoFocusTargetID", ReActionExAutoFocusTargetTweak.FeatureId, "AutoFocusTargetID"),
    ];

    private static readonly (string Original, string Feature, string Target)[] FloatMappings =
    [
        ("QueueThreshold", ReActionExQueueAdjustmentsTweak.FeatureId, "QueueThreshold"),
        ("QueueLockThreshold", ReActionExQueueAdjustmentsTweak.FeatureId, "QueueLockThreshold"),
        ("QueueActionLockout", ReActionExQueueAdjustmentsTweak.FeatureId, "QueueActionLockout"),
    ];

    public static void ImportOnce(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return;

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
            return;

        ImportFromFile(context, Path.Combine(configDirectory, "ReActionEx.json"));
    }

    /// <summary>Imports one original settings file. Returns true when the import completed.</summary>
    public static bool ImportFromFile(ModuleContext context, string path)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (context.Configuration.SettingsMigrationVersion >= OriginalSettingsMigrationVersion)
            return false;

        if (!File.Exists(path))
            return false;

        JObject original;
        try
        {
            original = JObject.Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            context.PluginLog.Error(ex, $"The original ReActionEX settings at '{path}' could not be imported.");
            return false;
        }

        if (context.Settings["Features"] is not JObject features)
        {
            features = new JObject();
            context.Settings["Features"] = features;
        }

        var added = new System.Collections.Generic.List<(JObject Feature, string Key)>();
        foreach (var (originalKey, featureId, targetKey) in BooleanMappings)
        {
            if (original[originalKey]?.Type != JTokenType.Boolean)
                continue;

            var feature = Feature(features, featureId);
            if (feature[targetKey] != null)
                continue;

            feature[targetKey] = original.Value<bool>(originalKey);
            added.Add((feature, targetKey));
        }

        foreach (var (originalKey, featureId, targetKey) in IntegerMappings)
        {
            if (original[originalKey]?.Type != JTokenType.Integer)
                continue;

            var feature = Feature(features, featureId);
            if (feature[targetKey] != null)
                continue;

            feature[targetKey] = original.Value<int>(originalKey);
            added.Add((feature, targetKey));
        }

        foreach (var (originalKey, featureId, targetKey) in FloatMappings)
        {
            if (original[originalKey]?.Type is not (JTokenType.Float or JTokenType.Integer))
                continue;

            var feature = Feature(features, featureId);
            if (feature[targetKey] != null)
                continue;

            feature[targetKey] = original.Value<float>(originalKey);
            added.Add((feature, targetKey));
        }

        var actionStacks = Feature(features, ReActionExActionStacksTweak.FeatureId);
        if (actionStacks["Stacks"] == null && original["ActionStacks"] is JArray stacks)
        {
            try
            {
                actionStacks["Stacks"] = JToken.FromObject(stacks.ToObject<System.Collections.Generic.List<ReActionStack>>() ?? []);
                added.Add((actionStacks, "Stacks"));

                if (actionStacks["Enabled"] == null)
                {
                    actionStacks["Enabled"] = (actionStacks["Stacks"] as JArray)?.Any(stack =>
                        stack["Actions"]?.Any() == true || stack["Items"]?.Any() == true) == true;
                    added.Add((actionStacks, "Enabled"));
                }
            }
            catch (JsonException ex)
            {
                context.PluginLog.Warning(ex, "The original ReActionEX action stacks could not be imported.");
            }
        }

        // The ground-target options share one vault switch; it is on when any original option is on.
        var groundTarget = Feature(features, ReActionExGroundTargetTweak.FeatureId);
        if (groundTarget["Enabled"] == null && original["EnableGroundTargetQueuing"]?.Type == JTokenType.Boolean)
        {
            groundTarget["Enabled"] = original.Value<bool>("EnableGroundTargetQueuing")
                || original["EnableInstantGroundTarget"]?.Value<bool>() == true
                || original["EnableBlockMiscInstantGroundTargets"]?.Value<bool>() == true;
            added.Add((groundTarget, "Enabled"));
        }

        // Camera-relative actions share one vault switch; it is on when any original option is on.
        var cameraRelative = Feature(features, ReActionExCameraRelativeActionsTweak.FeatureId);
        if (cameraRelative["Enabled"] == null
            && (original["EnableCameraRelativeDirectionals"]?.Type == JTokenType.Boolean
                || original["EnableCameraRelativeDashes"]?.Type == JTokenType.Boolean))
        {
            cameraRelative["Enabled"] = original["EnableCameraRelativeDirectionals"]?.Value<bool>() == true
                || original["EnableCameraRelativeDashes"]?.Value<bool>() == true;
            added.Add((cameraRelative, "Enabled"));
        }

        // Auto Focus Target has no separate switch upstream; it runs while a target id is set.
        var autoFocus = Feature(features, ReActionExAutoFocusTargetTweak.FeatureId);
        if (autoFocus["Enabled"] == null && original["AutoFocusTargetID"]?.Type == JTokenType.Integer)
        {
            autoFocus["Enabled"] = original.Value<int>("AutoFocusTargetID") != 0;
            added.Add((autoFocus, "Enabled"));
        }

        if (added.Count == 0)
            return false;

        var previousVersion = context.Configuration.SettingsMigrationVersion;
        context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
        if (context.SaveSettings())
            return true;

        foreach (var (feature, key) in added)
            feature.Remove(key);
        context.Configuration.SettingsMigrationVersion = previousVersion;
        return false;
    }

    private static JObject Feature(JObject features, string featureId)
    {
        if (features[featureId] is JObject feature)
            return feature;

        feature = new JObject();
        features[featureId] = feature;
        return feature;
    }
}

using AzusSecretVault.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;

namespace AzusSecretVault.Viwi;

/// <summary>
/// Imports the enabled VIWI options from the original <c>VIWI.json</c> exactly once.
/// The import is retried if the vault settings cannot be saved.
/// </summary>
internal static class ViwiSettingsImporter
{
    public const int OriginalSettingsMigrationVersion = 1;
    private const string CraftingImportFlag = "WorkshopCraftingImported";

    public static void ImportOnce(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var corePending = context.Configuration.SettingsMigrationVersion < OriginalSettingsMigrationVersion;
        var craftingPending = context.Settings[CraftingImportFlag]?.Type != JTokenType.Boolean
            || !context.Settings.Value<bool>(CraftingImportFlag);
        if (!corePending && !craftingPending)
            return;

        var configDirectory = context.PluginInterface.ConfigFile.DirectoryName;
        if (string.IsNullOrWhiteSpace(configDirectory))
            return;

        var path = Path.Combine(configDirectory, "VIWI.json");
        if (!File.Exists(path))
            return;

        JObject original;
        try
        {
            original = JObject.Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            context.PluginLog.Error(ex, $"The original VIWI settings at '{path}' could not be imported.");
            return;
        }

        if (context.Settings["Features"] is not JObject features)
        {
            features = new JObject();
            context.Settings["Features"] = features;
        }

        if (corePending)
        {
            var imported = false;
            if (original["AutoLogin"] is JObject autoLogin)
            {
                var feature = Feature(features, ViwiAutoLoginTweak.FeatureId);
                imported |= CopyBool(autoLogin, feature, "Enabled", "Enabled");
                imported |= CopyBool(autoLogin, feature, "RunLoginCommands", "RunLoginCommands");
                imported |= CopyInt(autoLogin, feature, "ServiceAccountIndex", "ServiceAccountIndex");
                imported |= CopyStringArray(autoLogin, feature, "LoginCommands", "LoginCommands");

                if (autoLogin["Current"] is JObject current)
                {
                    imported |= CopyString(current, feature, "CharacterName", "CharacterName");
                    imported |= CopyString(current, feature, "HomeWorldName", "HomeWorldName");
                    imported |= CopyInt(current, feature, "DataCenterID", "DataCenterId");
                    imported |= CopyString(current, feature, "CurrentWorldName", "CurrentWorldName");
                    imported |= CopyBool(current, feature, "Visiting", "VisitingWorld");
                    imported |= CopyInt(current, feature, "vDataCenterID", "VisitingDataCenterId");
                }
            }

            if (original["Workshoppa"] is JObject workshoppa)
            {
                var feature = Feature(features, ViwiWorkshoppaShopTweak.FeatureId);
                imported |= CopyBool(workshoppa, feature, "Enabled", "Enabled");
                imported |= CopyBool(workshoppa, feature, "EnableCeruleumTankCalculator", "CeruleumTankCalculator");
                imported |= CopyBool(workshoppa, feature, "EnableRepairKitCalculator", "RepairKitCalculator");
            }

            if (imported)
            {
                context.Configuration.SettingsMigrationVersion = OriginalSettingsMigrationVersion;
                if (!context.SaveSettings())
                    context.Configuration.SettingsMigrationVersion = 0;
            }
        }

        if (craftingPending)
            ImportWorkshopCrafting(context, features, original);
    }

    private static void ImportWorkshopCrafting(ModuleContext context, JObject features, JObject original)
    {
        if (original["Workshoppa"] is not JObject workshoppa)
            return;

        var feature = Feature(features, Workshoppa.WorkshoppaCraftTweak.FeatureId);
        CopyBool(workshoppa, feature, "Enabled", "Enabled");

        TryCopyList<Workshoppa.QueuedItem>(workshoppa, feature, "ItemQueue", context);
        TryCopyObject<Workshoppa.CurrentItem>(workshoppa, feature, "CurrentlyCraftedItem", context);
        TryCopyList<Workshoppa.Preset>(workshoppa, feature, "Presets", context);

        context.Settings[CraftingImportFlag] = true;
        if (!context.SaveSettings())
            context.Settings[CraftingImportFlag] = false;
    }

    private static void TryCopyList<T>(JObject source, JObject target, string key, ModuleContext context)
    {
        if (source[key] is not JArray array)
            return;

        try
        {
            target[key] = JToken.FromObject(array.ToObject<List<T>>() ?? []);
        }
        catch (JsonException ex)
        {
            context.PluginLog.Warning(ex, $"The original VIWI setting '{key}' could not be imported.");
        }
    }

    private static void TryCopyObject<T>(JObject source, JObject target, string key, ModuleContext context)
        where T : class
    {
        if (source[key] is not JObject obj)
            return;

        try
        {
            if (obj.ToObject<T>() is { } value)
                target[key] = JToken.FromObject(value);
        }
        catch (JsonException ex)
        {
            context.PluginLog.Warning(ex, $"The original VIWI setting '{key}' could not be imported.");
        }
    }

    private static JObject Feature(JObject features, string featureId)
    {
        if (features[featureId] is JObject feature)
            return feature;

        feature = new JObject();
        features[featureId] = feature;
        return feature;
    }

    private static bool CopyBool(JObject source, JObject target, string sourceKey, string targetKey)
    {
        if (source[sourceKey]?.Type != JTokenType.Boolean)
            return false;

        target[targetKey] = source.Value<bool>(sourceKey);
        return true;
    }

    private static bool CopyInt(JObject source, JObject target, string sourceKey, string targetKey)
    {
        if (source[sourceKey]?.Type != JTokenType.Integer)
            return false;

        target[targetKey] = source.Value<int>(sourceKey);
        return true;
    }

    private static bool CopyString(JObject source, JObject target, string sourceKey, string targetKey)
    {
        if (source[sourceKey]?.Type != JTokenType.String)
            return false;

        target[targetKey] = source.Value<string>(sourceKey);
        return true;
    }

    private static bool CopyStringArray(JObject source, JObject target, string sourceKey, string targetKey)
    {
        if (source[sourceKey] is not JArray array)
            return false;

        var result = new JArray();
        foreach (var token in array)
        {
            if (token.Type == JTokenType.String)
                result.Add(token.Value<string>());
        }

        target[targetKey] = result;
        return true;
    }
}

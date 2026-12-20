using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.Cammy;

/// <summary>The upstream Cammy view-bob modes.</summary>
internal enum CammyViewBobSetting
{
    Disabled,
    FirstPerson,
    OutOfCombat,
    Always,
}

/// <summary>The upstream Cammy death-camera modes.</summary>
internal enum CammyDeathCamSetting
{
    Disabled,
    Spectate,
    FreeCam,
}

/// <summary>A camera preset adapted from Cammy's CameraConfigPreset.</summary>
internal sealed class CammyPresetSettings
{
    public string Name = "New Preset";
    public bool UseStartOnLogin;
    public bool UseStartZoom;
    public float StartZoom = 6f;
    public float MinZoom = 1.5f;
    public float MaxZoom = 20f;
    public float ZoomDelta = 0.75f;
    public bool UseStartFoV;
    public float StartFoV = 0.78f;
    public float MinFoV = 0.69f;
    public float MaxFoV = 0.78f;
    public float FoVDelta = 0.08726646751f;
    public float MinVRotation = -1.483530f;
    public float MaxVRotation = 0.785398f;
    public float HeightOffset;
    public float SideOffset;
    public float Tilt;
    public float LookAtHeightOffset;
    public CammyViewBobSetting ViewBobMode;
    public int ConditionSet = -1;

    public CammyPresetSettings Clone() => new()
    {
        Name = Name,
        UseStartOnLogin = UseStartOnLogin,
        UseStartZoom = UseStartZoom,
        StartZoom = StartZoom,
        MinZoom = MinZoom,
        MaxZoom = MaxZoom,
        ZoomDelta = ZoomDelta,
        UseStartFoV = UseStartFoV,
        StartFoV = StartFoV,
        MinFoV = MinFoV,
        MaxFoV = MaxFoV,
        FoVDelta = FoVDelta,
        MinVRotation = MinVRotation,
        MaxVRotation = MaxVRotation,
        HeightOffset = HeightOffset,
        SideOffset = SideOffset,
        Tilt = Tilt,
        LookAtHeightOffset = LookAtHeightOffset,
        ViewBobMode = ViewBobMode,
        ConditionSet = ConditionSet,
    };
}

/// <summary>The complete Cammy configuration stored inside the module's JObject.</summary>
internal sealed class CammySettings
{
    private static readonly JsonSerializer Serializer = JsonSerializer.CreateDefault();

    public List<CammyPresetSettings> Presets = [];
    public int PresetOverrideIndex = -1;
    public string PresetOverrideName = string.Empty;
    public bool EnableCameraNoClippy;
    public CammyDeathCamSetting DeathCamMode;
    public bool EnableAdvancedFreeCamControls;
    public bool FadeOutAdvancedFreeCamControls;

    public static CammySettings Load(JObject source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var settings = new CammySettings();
        if (source[nameof(Presets)] is JArray presets)
        {
            foreach (var token in presets)
            {
                if (token is not JObject presetObject)
                    continue;

                try
                {
                    var presetValues = (JObject)presetObject.DeepClone();
                    var viewBobToken = presetValues[nameof(CammyPresetSettings.ViewBobMode)];
                    presetValues.Remove(nameof(CammyPresetSettings.ViewBobMode));

                    var preset = presetValues.ToObject<CammyPresetSettings>(Serializer)
                        ?? new CammyPresetSettings();
                    preset.ViewBobMode = ParseViewBobMode(viewBobToken);
                    settings.Presets.Add(preset);
                }
                catch (JsonException)
                {
                    // A malformed individual preset is ignored; the remaining presets stay usable.
                }
            }
        }

        if (source[nameof(PresetOverrideIndex)]?.Type == JTokenType.Integer)
            settings.PresetOverrideIndex = source.Value<int>(nameof(PresetOverrideIndex));
        if (source[nameof(PresetOverrideName)]?.Type == JTokenType.String)
            settings.PresetOverrideName = source.Value<string>(nameof(PresetOverrideName)) ?? string.Empty;

        settings.EnableCameraNoClippy = source[nameof(EnableCameraNoClippy)]?.Type == JTokenType.Boolean
            && source.Value<bool>(nameof(EnableCameraNoClippy));
        settings.EnableAdvancedFreeCamControls = source[nameof(EnableAdvancedFreeCamControls)]?.Type == JTokenType.Boolean
            && source.Value<bool>(nameof(EnableAdvancedFreeCamControls));
        settings.FadeOutAdvancedFreeCamControls = source[nameof(FadeOutAdvancedFreeCamControls)]?.Type == JTokenType.Boolean
            && source.Value<bool>(nameof(FadeOutAdvancedFreeCamControls));
        settings.DeathCamMode = ParseDeathCamMode(source[nameof(DeathCamMode)]);
        return settings;
    }

    public void SaveTo(JObject target)
    {
        ArgumentNullException.ThrowIfNull(target);

        target[nameof(Presets)] = JArray.FromObject(Presets, Serializer);
        target[nameof(PresetOverrideIndex)] = PresetOverrideIndex;
        target[nameof(PresetOverrideName)] = PresetOverrideName;
        target[nameof(EnableCameraNoClippy)] = EnableCameraNoClippy;
        target[nameof(DeathCamMode)] = (int)DeathCamMode;
        target[nameof(EnableAdvancedFreeCamControls)] = EnableAdvancedFreeCamControls;
        target[nameof(FadeOutAdvancedFreeCamControls)] = FadeOutAdvancedFreeCamControls;
    }

    private static CammyDeathCamSetting ParseDeathCamMode(JToken? token)
    {
        if (token is null)
            return CammyDeathCamSetting.Disabled;

        if (token.Type == JTokenType.Integer && Enum.IsDefined((CammyDeathCamSetting)token.Value<int>()))
            return (CammyDeathCamSetting)token.Value<int>();

        return token.Type == JTokenType.String
            && Enum.TryParse(token.Value<string>(), ignoreCase: true, out CammyDeathCamSetting parsed)
                ? parsed
                : CammyDeathCamSetting.Disabled;
    }

    private static CammyViewBobSetting ParseViewBobMode(JToken? token)
    {
        if (token is null)
            return CammyViewBobSetting.Disabled;

        if (token.Type == JTokenType.Integer && Enum.IsDefined((CammyViewBobSetting)token.Value<int>()))
            return (CammyViewBobSetting)token.Value<int>();

        return token.Type == JTokenType.String
            && Enum.TryParse(token.Value<string>(), ignoreCase: true, out CammyViewBobSetting parsed)
                ? parsed
                : CammyViewBobSetting.Disabled;
    }
}

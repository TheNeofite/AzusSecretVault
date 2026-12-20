using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.Bdth;

/// <summary>The BDTH configuration stored inside the module's isolated JObject.</summary>
internal sealed class BdthSettings
{
    public bool UseGizmo;
    public bool DoSnap;
    public float Drag = 0.05f;
    public bool SortByDistance;
    public bool AutoVisible = true;
    public bool PlaceAnywhere;
    public bool DisplayFurnishingList = true;
    public bool DisplayInventory = true;

    public static BdthSettings Load(JObject source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var settings = new BdthSettings
        {
            UseGizmo = ReadBool(source, nameof(UseGizmo), false),
            DoSnap = ReadBool(source, nameof(DoSnap), false),
            Drag = ReadFloat(source, nameof(Drag), 0.05f),
            SortByDistance = ReadBool(source, nameof(SortByDistance), false),
            AutoVisible = ReadBool(source, nameof(AutoVisible), true),
            PlaceAnywhere = ReadBool(source, nameof(PlaceAnywhere), false),
            DisplayFurnishingList = ReadBool(source, nameof(DisplayFurnishingList), true),
            DisplayInventory = ReadBool(source, nameof(DisplayInventory), true),
        };
        settings.Normalize();
        return settings;
    }

    public void SaveTo(JObject target)
    {
        ArgumentNullException.ThrowIfNull(target);

        Normalize();
        target[nameof(UseGizmo)] = UseGizmo;
        target[nameof(DoSnap)] = DoSnap;
        target[nameof(Drag)] = Drag;
        target[nameof(SortByDistance)] = SortByDistance;
        target[nameof(AutoVisible)] = AutoVisible;
        target[nameof(PlaceAnywhere)] = PlaceAnywhere;
        target[nameof(DisplayFurnishingList)] = DisplayFurnishingList;
        target[nameof(DisplayInventory)] = DisplayInventory;
    }

    public void Normalize()
    {
        if (!float.IsFinite(Drag))
            Drag = 0.05f;

        Drag = Math.Clamp(Drag, 0.001f, 10f);
    }

    private static bool ReadBool(JObject source, string key, bool fallback)
    {
        var token = source[key];
        if (token is null || token.Type == JTokenType.Null)
            return fallback;

        try
        {
            return token.Value<bool>();
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return fallback;
        }
    }

    private static float ReadFloat(JObject source, string key, float fallback)
    {
        var token = source[key];
        if (token is null || token.Type == JTokenType.Null)
            return fallback;

        try
        {
            var value = token.Value<float>();
            return float.IsFinite(value) ? value : fallback;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return fallback;
        }
    }
}

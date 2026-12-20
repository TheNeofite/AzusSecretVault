using Newtonsoft.Json.Linq;
using System;
using System.Numerics;

namespace AzusSecretVault.Ping;

/// <summary>The PingPlugin options stored in this module's isolated settings object.</summary>
internal sealed class PingSettings
{
    public static readonly Vector4 DefaultMonitorFontColor = new(1f, 1f, 0f, 1f);
    public static readonly Vector4 DefaultMonitorErrorFontColor = new(1f, 0f, 0f, 1f);
    public static readonly Vector2 DefaultMonitorPosition = new(300, 150);
    public static readonly Vector2 DefaultGraphPosition = new(600, 150);

    public bool MonitorIsVisible { get; set; } = true;
    public bool GraphIsVisible { get; set; }
    public bool ShowInServerBar { get; set; }
    public bool ServerBarDisplayLast { get; set; } = true;
    public bool ServerBarDisplayAverage { get; set; }
    public bool LockWindows { get; set; }
    public bool ClickThrough { get; set; }
    public bool HideOverlaysDuringCutscenes { get; set; }
    public bool MinimalDisplay { get; set; }
    public bool HideErrors { get; set; }
    public bool HideAveragePing { get; set; }
    public bool HideLastPing { get; set; }
    public int PingQueueSize { get; set; } = 20;
    public float MonitorBgAlpha { get; set; }
    public Vector4 MonitorFontColor { get; set; } = DefaultMonitorFontColor;
    public Vector4 MonitorErrorFontColor { get; set; } = DefaultMonitorErrorFontColor;
    public Vector2 MonitorPosition { get; set; } = DefaultMonitorPosition;
    public Vector2 GraphPosition { get; set; } = DefaultGraphPosition;

    public static PingSettings Load(JObject source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var settings = new PingSettings
        {
            MonitorIsVisible = ReadBool(source, nameof(MonitorIsVisible), true),
            GraphIsVisible = ReadBool(source, nameof(GraphIsVisible), false),
            ShowInServerBar = ReadBool(source, nameof(ShowInServerBar), false),
            ServerBarDisplayLast = ReadBool(source, nameof(ServerBarDisplayLast), true),
            ServerBarDisplayAverage = ReadBool(source, nameof(ServerBarDisplayAverage), false),
            LockWindows = ReadBool(source, nameof(LockWindows), false),
            ClickThrough = ReadBool(source, nameof(ClickThrough), false),
            HideOverlaysDuringCutscenes = ReadBool(source, nameof(HideOverlaysDuringCutscenes), false),
            MinimalDisplay = ReadBool(source, nameof(MinimalDisplay), false),
            HideErrors = ReadBool(source, nameof(HideErrors), false),
            HideAveragePing = ReadBool(source, nameof(HideAveragePing), false),
            HideLastPing = ReadBool(source, nameof(HideLastPing), false),
            PingQueueSize = ReadInt(source, nameof(PingQueueSize)) ?? 20,
            MonitorBgAlpha = ReadFloat(source, nameof(MonitorBgAlpha)) ?? 0f,
            MonitorFontColor = ReadColor(source, nameof(MonitorFontColor), DefaultMonitorFontColor),
            MonitorErrorFontColor = ReadColor(source, nameof(MonitorErrorFontColor), DefaultMonitorErrorFontColor),
            MonitorPosition = ReadVector2(source, nameof(MonitorPosition), DefaultMonitorPosition),
            GraphPosition = ReadVector2(source, nameof(GraphPosition), DefaultGraphPosition),
        };

        settings.Normalize();
        return settings;
    }

    public void SaveTo(JObject target)
    {
        ArgumentNullException.ThrowIfNull(target);

        Normalize();
        target[nameof(MonitorIsVisible)] = MonitorIsVisible;
        target[nameof(GraphIsVisible)] = GraphIsVisible;
        target[nameof(ShowInServerBar)] = ShowInServerBar;
        target[nameof(ServerBarDisplayLast)] = ServerBarDisplayLast;
        target[nameof(ServerBarDisplayAverage)] = ServerBarDisplayAverage;
        target[nameof(LockWindows)] = LockWindows;
        target[nameof(ClickThrough)] = ClickThrough;
        target[nameof(HideOverlaysDuringCutscenes)] = HideOverlaysDuringCutscenes;
        target[nameof(MinimalDisplay)] = MinimalDisplay;
        target[nameof(HideErrors)] = HideErrors;
        target[nameof(HideAveragePing)] = HideAveragePing;
        target[nameof(HideLastPing)] = HideLastPing;
        target[nameof(PingQueueSize)] = PingQueueSize;
        target[nameof(MonitorBgAlpha)] = MonitorBgAlpha;
        target[nameof(MonitorFontColor)] = WriteColor(MonitorFontColor);
        target[nameof(MonitorErrorFontColor)] = WriteColor(MonitorErrorFontColor);
        target[nameof(MonitorPosition)] = new JArray(MonitorPosition.X, MonitorPosition.Y);
        target[nameof(GraphPosition)] = new JArray(GraphPosition.X, GraphPosition.Y);
    }

    public void Normalize()
    {
        PingQueueSize = Math.Clamp(PingQueueSize, 1, 1000);
        MonitorBgAlpha = Math.Clamp(MonitorBgAlpha, 0f, 1f);
        MonitorPosition = SanitizePosition(MonitorPosition, DefaultMonitorPosition);
        GraphPosition = SanitizePosition(GraphPosition, DefaultGraphPosition);
        MonitorFontColor = ClampColor(MonitorFontColor);
        MonitorErrorFontColor = ClampColor(MonitorErrorFontColor);
    }

    public void ResetWindowPositions()
    {
        MonitorPosition = DefaultMonitorPosition;
        GraphPosition = DefaultGraphPosition;
    }

    private static Vector2 SanitizePosition(Vector2 position, Vector2 fallback)
        => float.IsFinite(position.X) && float.IsFinite(position.Y) ? position : fallback;

    private static Vector4 ClampColor(Vector4 color) => new(
        Math.Clamp(color.X, 0f, 1f),
        Math.Clamp(color.Y, 0f, 1f),
        Math.Clamp(color.Z, 0f, 1f),
        Math.Clamp(color.W, 0f, 1f));

    private static JArray WriteColor(Vector4 color) => new(color.X, color.Y, color.Z, color.W);

    private static Vector4 ReadColor(JObject source, string key, Vector4 fallback)
    {
        if (source[key] is not JArray { Count: 4 } array)
            return fallback;

        try
        {
            return new Vector4(
                array[0].Value<float>(),
                array[1].Value<float>(),
                array[2].Value<float>(),
                array[3].Value<float>());
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return fallback;
        }
    }

    private static Vector2 ReadVector2(JObject source, string key, Vector2 fallback)
    {
        if (source[key] is not JArray { Count: 2 } array)
            return fallback;

        try
        {
            return new Vector2(array[0].Value<float>(), array[1].Value<float>());
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return fallback;
        }
    }

    private static bool ReadBool(JObject source, string key, bool fallback)
        => source[key]?.Type == JTokenType.Boolean ? source.Value<bool>(key) : fallback;

    private static int? ReadInt(JObject source, string key)
    {
        if (source[key]?.Type != JTokenType.Integer)
            return null;

        try
        {
            return source.Value<int>(key);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    private static float? ReadFloat(JObject source, string key)
    {
        if (source[key]?.Type is not (JTokenType.Float or JTokenType.Integer))
            return null;

        try
        {
            return source.Value<float>(key);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }
}

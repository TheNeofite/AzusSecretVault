using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.PandorasBox;

/// <summary>
/// Typed access to the per-feature settings objects. Values imported from the original
/// Pandora's Box configuration keep their upstream names and types.
/// </summary>
internal static class PandoraJson
{
    public static bool Bool(JObject config, string key, bool fallback)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config[key]?.Type == JTokenType.Boolean ? config.Value<bool>(key) : fallback;
    }

    public static int Int(JObject config, string key, int fallback)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config[key]?.Type == JTokenType.Integer ? config.Value<int>(key) : fallback;
    }

    public static float Float(JObject config, string key, float fallback)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config[key]?.Type is JTokenType.Float or JTokenType.Integer
            ? config.Value<float>(key)
            : fallback;
    }

    public static uint UInt(JObject config, string key, uint fallback)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config[key]?.Type == JTokenType.Integer ? config.Value<uint>(key) : fallback;
    }

    public static string String(JObject config, string key, string fallback)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config[key]?.Type == JTokenType.String ? config.Value<string>(key) ?? fallback : fallback;
    }
}

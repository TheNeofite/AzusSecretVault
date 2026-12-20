using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.Physics;

/// <summary>The High FPS Physics options stored in this module's isolated settings object.</summary>
internal sealed class PhysicsSettings
{
    public const float DefaultTargetFps = 60f;
    public const float MinTargetFps = 1f;
    public const float MaxTargetFps = 240f;

    public bool EnableOnStartup { get; set; }

    public float TargetFps { get; set; } = DefaultTargetFps;

    public static PhysicsSettings Load(JObject source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var settings = new PhysicsSettings
        {
            EnableOnStartup = source[nameof(EnableOnStartup)]?.Type == JTokenType.Boolean
                && source.Value<bool>(nameof(EnableOnStartup)),
            TargetFps = source[nameof(TargetFps)]?.Type == JTokenType.Float
                || source[nameof(TargetFps)]?.Type == JTokenType.Integer
                    ? source.Value<float>(nameof(TargetFps))
                    : DefaultTargetFps,
        };

        settings.Normalize();
        return settings;
    }

    public void SaveTo(JObject target)
    {
        ArgumentNullException.ThrowIfNull(target);

        Normalize();
        target[nameof(EnableOnStartup)] = EnableOnStartup;
        target[nameof(TargetFps)] = TargetFps;
    }

    public void Normalize()
    {
        // Math.Clamp lets NaN through, and a NaN frame time would make the catch-up loop in
        // PhysicsFix run practically forever.
        if (!float.IsFinite(TargetFps))
            TargetFps = DefaultTargetFps;

        TargetFps = Math.Clamp(TargetFps, MinTargetFps, MaxTargetFps);
    }
}

using System;
using System.Globalization;
using System.Numerics;

namespace AzusSecretVault.Bdth;

internal enum BdthCommandKind
{
    Open,
    Position,
    List,
    Debug,
    Reset,
    Help,
    Invalid,
}

internal readonly record struct BdthCommand(
    BdthCommandKind Kind,
    Vector3 Position = default,
    float? RotationRadians = null,
    string? Error = null);

/// <summary>Parses the arguments accepted below <c>/azu bdth</c>.</summary>
internal static class BdthCommandParser
{
    public static BdthCommand Parse(string? arguments)
    {
        var input = arguments?.Trim() ?? string.Empty;
        if (input.Length == 0)
            return new BdthCommand(BdthCommandKind.Open);

        var tokens = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            return new BdthCommand(BdthCommandKind.Open);

        if (tokens.Length == 1)
        {
            if (tokens[0].Equals("list", StringComparison.OrdinalIgnoreCase))
                return new BdthCommand(BdthCommandKind.List);
            if (tokens[0].Equals("debug", StringComparison.OrdinalIgnoreCase))
                return new BdthCommand(BdthCommandKind.Debug);
            if (tokens[0].Equals("reset", StringComparison.OrdinalIgnoreCase))
                return new BdthCommand(BdthCommandKind.Reset);
            if (tokens[0].Equals("help", StringComparison.OrdinalIgnoreCase))
                return new BdthCommand(BdthCommandKind.Help);
        }

        if (tokens.Length < 3)
        {
            return new BdthCommand(
                BdthCommandKind.Invalid,
                Error: "Invalid usage: /azu bdth [list|debug|reset|help|x y z [rotation]]");
        }

        if (!TryParseFinite(tokens[0], out var x)
            || !TryParseFinite(tokens[1], out var y)
            || !TryParseFinite(tokens[2], out var z))
        {
            return new BdthCommand(
                BdthCommandKind.Invalid,
                Error: "Position coordinates must be finite numbers.");
        }

        float? rotationRadians = null;
        if (tokens.Length >= 4)
        {
            if (!TryParseFinite(tokens[3], out var rotation))
            {
                return new BdthCommand(
                    BdthCommandKind.Invalid,
                    Error: "Rotation must be a finite number in radians.");
            }

            rotationRadians = rotation;
        }

        return new BdthCommand(
            BdthCommandKind.Position,
            new Vector3(x, y, z),
            rotationRadians);
    }

    private static bool TryParseFinite(string text, out float value)
        => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && float.IsFinite(value);
}

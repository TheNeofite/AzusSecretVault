using FFXIVClientStructs.FFXIV.Client.Game.Object;
using System;
using System.Numerics;

namespace AzusSecretVault.Bdth;

/// <summary>Euler-angle and distance helpers adapted from BDTHPlugin's Util.cs.</summary>
internal static class BdthUtil
{
    private const float Deg2Rad = (float)(Math.PI * 2) / 360;
    private const float Rad2Deg = (float)(360 / (Math.PI * 2));

    public static Quaternion ToQuaternion(Vector3 eulerDegrees)
    {
        var xOver2 = eulerDegrees.X * Deg2Rad * 0.5f;
        var yOver2 = eulerDegrees.Y * Deg2Rad * 0.5f;
        var zOver2 = eulerDegrees.Z * Deg2Rad * 0.5f;

        var sinXOver2 = MathF.Sin(xOver2);
        var cosXOver2 = MathF.Cos(xOver2);
        var sinYOver2 = MathF.Sin(yOver2);
        var cosYOver2 = MathF.Cos(yOver2);
        var sinZOver2 = MathF.Sin(zOver2);
        var cosZOver2 = MathF.Cos(zOver2);

        Quaternion result;
        result.X = cosYOver2 * sinXOver2 * cosZOver2 + sinYOver2 * cosXOver2 * sinZOver2;
        result.Y = sinYOver2 * cosXOver2 * cosZOver2 - cosYOver2 * sinXOver2 * sinZOver2;
        result.Z = cosYOver2 * cosXOver2 * sinZOver2 - sinYOver2 * sinXOver2 * cosZOver2;
        result.W = cosYOver2 * cosXOver2 * cosZOver2 + sinYOver2 * sinXOver2 * sinZOver2;
        return result;
    }

    public static Vector3 FromQuaternion(Quaternion rotation)
    {
        var q = new Quaternion(rotation.W, rotation.Z, rotation.X, rotation.Y);
        var pitchYawRoll = new Vector3
        {
            Y = MathF.Atan2(2f * q.X * q.W + 2f * q.Y * q.Z, 1 - 2f * (q.Z * q.Z + q.W * q.W)),
            X = MathF.Asin(Math.Clamp(2f * (q.X * q.Z - q.W * q.Y), -1f, 1f)),
            Z = MathF.Atan2(2f * q.X * q.Y + 2f * q.Z * q.W, 1 - 2f * (q.Y * q.Y + q.Z * q.Z)),
        };

        pitchYawRoll.X *= Rad2Deg;
        pitchYawRoll.Y *= Rad2Deg;
        pitchYawRoll.Z *= Rad2Deg;
        return pitchYawRoll;
    }

    public static float DistanceFromPlayer(GameObject obj, Vector3 playerPosition)
        => Vector3.Distance(playerPosition, obj.Position);
}

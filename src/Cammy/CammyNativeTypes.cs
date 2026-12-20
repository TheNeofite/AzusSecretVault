using System;
using System.Runtime.InteropServices;

namespace AzusSecretVault.Cammy;

/// <summary>The one-byte boolean representation used by the upstream camera functions.</summary>
[StructLayout(LayoutKind.Sequential, Size = 1)]
internal readonly struct CammyBool : IComparable<CammyBool>, IEquatable<CammyBool>
{
    [MarshalAs(UnmanagedType.U1)]
    private readonly bool _value;

    public CammyBool(byte value) => _value = value != 0;
    public CammyBool(bool value) => _value = value;

    public static bool operator ==(CammyBool left, CammyBool right) => left._value == right._value;
    public static bool operator !=(CammyBool left, CammyBool right) => left._value != right._value;
    public static implicit operator bool(CammyBool value) => value._value;
    public static implicit operator CammyBool(bool value) => new(value);
    public static implicit operator byte(CammyBool value) => (byte)(value._value ? 1 : 0);
    public static implicit operator CammyBool(byte value) => new(value);

    public bool Equals(CammyBool other) => _value.Equals(other._value);
    public override bool Equals(object? obj) => obj is CammyBool other && Equals(other);
    public int CompareTo(CammyBool other) => _value.CompareTo(other._value);
    public override int GetHashCode() => _value.GetHashCode();
    public override string ToString() => _value.ToString();
}

/// <summary>
/// The camera memory layout used by Cammy v2.1.1.2 and its Hypostasis dependency.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 0x2C0)]
internal unsafe struct CammyGameCamera
{
    [FieldOffset(0x0)] public nint* VTable;
    [FieldOffset(0x60)] public float X;
    [FieldOffset(0x64)] public float Y;
    [FieldOffset(0x68)] public float Z;
    [FieldOffset(0x90)] public float LookAtX;
    [FieldOffset(0x94)] public float LookAtY;
    [FieldOffset(0x98)] public float LookAtZ;
    [FieldOffset(0x124)] public float CurrentZoom;
    [FieldOffset(0x128)] public float MinZoom;
    [FieldOffset(0x12C)] public float MaxZoom;
    [FieldOffset(0x130)] public float CurrentFoV;
    [FieldOffset(0x134)] public float MinFoV;
    [FieldOffset(0x138)] public float MaxFoV;
    [FieldOffset(0x13C)] public float AddedFoV;
    [FieldOffset(0x140)] public float CurrentHRotation;
    [FieldOffset(0x144)] public float CurrentVRotation;
    [FieldOffset(0x148)] public float HRotationDelta;
    [FieldOffset(0x158)] public float MinVRotation;
    [FieldOffset(0x15C)] public float MaxVRotation;
    [FieldOffset(0x170)] public float Tilt;
    [FieldOffset(0x180)] public int Mode;
    [FieldOffset(0x184)] public int ControlType;
    [FieldOffset(0x18C)] public float InterpolatedZoom;
    [FieldOffset(0x1A0)] public float Transition;
    [FieldOffset(0x1C0)] public float ViewX;
    [FieldOffset(0x1C4)] public float ViewY;
    [FieldOffset(0x1C8)] public float ViewZ;
    [FieldOffset(0x1F4)] public byte IsFlipped;
    [FieldOffset(0x22C)] public float InterpolatedY;
    [FieldOffset(0x234)] public float LookAtHeightOffset;
    [FieldOffset(0x238)] public byte ResetLookAtHeightOffset;
    [FieldOffset(0x240)] public float InterpolatedLookAtHeightOffset;
}

/// <summary>The lobby-only camera fields that are outside the world camera allocation.</summary>
[StructLayout(LayoutKind.Explicit, Size = 0x320)]
internal unsafe struct CammyLobbyCamera
{
    [FieldOffset(0x2C0)] public byte LockPosition;
    [FieldOffset(0x2D4)] public float LookAtY2;
}

/// <summary>The input-data layout used by Cammy's Free Cam hooks.</summary>
[StructLayout(LayoutKind.Explicit, Size = 0xA20)]
internal unsafe struct CammyInputData
{
    [FieldOffset(0x9B4)] public int InputIdCount;
}

/// <summary>The emote-controller layout used by Cammy's input blocker.</summary>
[StructLayout(LayoutKind.Explicit)]
internal unsafe struct CammyEmoteController
{
}

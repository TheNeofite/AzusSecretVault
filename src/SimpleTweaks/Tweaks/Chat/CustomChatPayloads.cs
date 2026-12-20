using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using System;
using System.IO;
using System.Numerics;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>A raw SeString payload that is not part of the Dalamud payload set.</summary>
internal abstract class CustomPayload : Payload
{
    public RawPayload AsRaw() => new(Encode());
}

/// <summary>Starts a foreground colour that is not limited to the game's UI colour table.</summary>
internal abstract class AbstractColorPayload : CustomPayload
{
    public byte Red { get; set; }

    public byte Green { get; set; }

    public byte Blue { get; set; }

    public abstract byte ChunkType { get; }

    public override PayloadType Type => PayloadType.Unknown;

    protected override byte[] EncodeImpl()
        => [START_BYTE, ChunkType, 0x05, 0xF6, Red, Green, Blue, END_BYTE];

    protected override void DecodeImpl(BinaryReader reader, long endOfStream)
    {
    }
}

/// <summary>Ends a foreground colour started by <see cref="AbstractColorPayload"/>.</summary>
internal abstract class AbstractColorEndPayload : CustomPayload
{
    public abstract byte ChunkType { get; }

    public override PayloadType Type => PayloadType.Unknown;

    protected override byte[] EncodeImpl() => [START_BYTE, ChunkType, 0x02, 0xEC, END_BYTE];

    protected override void DecodeImpl(BinaryReader reader, long endOfStream)
    {
    }
}

internal sealed class ColorPayload : AbstractColorPayload
{
    public override byte ChunkType => 0x13;

    public ColorPayload(Vector3 color)
    {
        Red = Math.Max((byte)1, (byte)(color.X * 255f));
        Green = Math.Max((byte)1, (byte)(color.Y * 255f));
        Blue = Math.Max((byte)1, (byte)(color.Z * 255f));
    }
}

internal sealed class ColorEndPayload : AbstractColorEndPayload
{
    public override byte ChunkType => 0x13;
}

internal sealed class GlowPayload : AbstractColorPayload
{
    public override byte ChunkType => 0x14;

    public GlowPayload(Vector3 color)
    {
        Red = Math.Max((byte)1, (byte)(color.X * 255f));
        Green = Math.Max((byte)1, (byte)(color.Y * 255f));
        Blue = Math.Max((byte)1, (byte)(color.Z * 255f));
    }
}

internal sealed class GlowEndPayload : AbstractColorEndPayload
{
    public override byte ChunkType => 0x14;
}

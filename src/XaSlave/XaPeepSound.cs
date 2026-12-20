// Adapted from DalamudDebugTools' sibling source XA-Slave (xaio), XAPeepSoundPlayer.cs,
// https://github.com/xa-io/XA-Slave. The Vault port replaces the NAudio/DirectSound
// dependency with a generated PCM wave played through winmm PlaySound, so the configured
// volume can still be applied by scaling the samples.
using Dalamud.Plugin.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace AzusSecretVault.XaSlave;

/// <summary>Plays the XA Peep alert tone with the configured volume.</summary>
internal static class XaPeepSound
{
    private const int SampleRate = 44100;
    private const float ToneAmplitude = 0.90f;
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndMemory = 0x0004;

    private static readonly float[] BaseFrequencies =
    [
        392.00f, 415.30f, 440.00f, 466.16f, 493.88f, 523.25f, 554.37f, 587.33f,
        622.25f, 659.25f, 698.46f, 739.99f, 783.99f, 830.61f, 880.00f, 932.33f,
    ];

    private static GCHandle _buffer;

    /// <summary>
    /// Plays one alert tone. Returns false when the custom playback is unavailable, so the
    /// caller can fall back to the game's own sound effect.
    /// </summary>
    public static bool TryPlay(int soundEffectId, float volume, IPluginLog log)
    {
        if (soundEffectId <= 0)
            return false;

        try
        {
            var wave = BuildWave(soundEffectId, Math.Clamp(volume, 0f, 1f));
            Stop();

            _buffer = GCHandle.Alloc(wave, GCHandleType.Pinned);
            if (PlaySound(_buffer.AddrOfPinnedObject(), nint.Zero, SndMemory | SndAsync | SndNoDefault))
                return true;

            Stop();
            return false;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            log.Debug(ex, "XA Peep: the custom alert sound could not be played.");
            return false;
        }
    }

    /// <summary>Stops the current alert and releases its pinned buffer.</summary>
    public static void Stop()
    {
        if (_buffer.IsAllocated)
        {
            PlaySound(nint.Zero, nint.Zero, 0);
            _buffer.Free();
        }
    }

    private static byte[] BuildWave(int soundEffectId, float volume)
    {
        var samples = new List<short>();
        foreach (var (frequency, durationMs) in GetSegments(soundEffectId))
        {
            WriteTone(samples, frequency, durationMs, volume);
            WriteSilence(samples, 35);
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var dataBytes = samples.Count * sizeof(short);

        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (var sample in samples)
            writer.Write(sample);

        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteTone(List<short> samples, float frequency, int durationMs, float volume)
    {
        var count = Math.Max(1, (int)(SampleRate * (durationMs / 1000d)));
        for (var i = 0; i < count; i++)
        {
            var envelope = GetEnvelope(i, count);
            var value = MathF.Sin((2f * MathF.PI * frequency * i) / SampleRate) * ToneAmplitude * envelope * volume;
            samples.Add((short)Math.Clamp(value * short.MaxValue, short.MinValue, short.MaxValue));
        }
    }

    private static void WriteSilence(List<short> samples, int durationMs)
    {
        var count = Math.Max(1, (int)(SampleRate * (durationMs / 1000d)));
        for (var i = 0; i < count; i++)
            samples.Add(0);
    }

    private static float GetEnvelope(int sampleIndex, int totalSamples)
    {
        var attackSamples = Math.Max(1, totalSamples / 12);
        var releaseSamples = Math.Max(1, totalSamples / 8);

        if (sampleIndex < attackSamples)
            return sampleIndex / (float)attackSamples;

        var releaseStart = totalSamples - releaseSamples;
        if (sampleIndex >= releaseStart)
            return Math.Max(0f, (totalSamples - sampleIndex) / (float)releaseSamples);

        return 1f;
    }

    private static IEnumerable<(float Frequency, int DurationMs)> GetSegments(int soundEffectId)
    {
        var id = Math.Clamp(soundEffectId, 1, BaseFrequencies.Length);
        var baseFrequency = BaseFrequencies[id - 1];
        return id switch
        {
            <= 4 =>
            [
                (baseFrequency, 180 + (id * 10)),
            ],
            <= 8 =>
            [
                (baseFrequency, 120),
                (baseFrequency * 1.12f, 120),
            ],
            <= 12 =>
            [
                (baseFrequency, 90),
                (baseFrequency * 1.20f, 90),
                (baseFrequency, 110),
            ],
            _ =>
            [
                (baseFrequency, 75),
                (baseFrequency * 1.12f, 75),
                (baseFrequency * 1.25f, 75),
                (baseFrequency * 1.50f, 95),
            ],
        };
    }

    [DllImport("winmm.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(nint sound, nint module, uint flags);
}

using AzusSecretVault.Core;
using Dalamud.Hooking;
using System;

namespace AzusSecretVault.Physics;

/// <summary>
/// Runs the bone simulator at most once per configured physics frame, throttling the game's
/// physics to the configured FPS. Port of the High FPS Physics plugin's hook.
/// </summary>
internal sealed class PhysicsFix : IDisposable
{
    private const string BoneSimulatorUpdateSignature =
        "40 55 53 56 41 57 48 8D AC 24 ?? ?? ?? ?? 48 81 EC ?? ?? ?? ?? 44 0F 29 94 24";

    private readonly Hook<PhysicsSkipDelegate>? _hook;
    private TimeSlice _currentSlice;
    private long _expectedFrameTime;
    private bool _executePhysics;
    private bool _disposed;

    private delegate void PhysicsSkipDelegate(nint a1, nint a2);

    public PhysicsFix(ModuleContext context, float targetFps)
    {
        ArgumentNullException.ThrowIfNull(context);

        _currentSlice = new TimeSlice(DateTime.Now.Ticks, 0);
        RecalculateExpectedFrametime(targetFps);

        if (!context.SigScanner.TryScanText(BoneSimulatorUpdateSignature, out var address)
            || address == nint.Zero)
        {
            Error = "The physics update function was not found in this game version.";
            return;
        }

        _hook = context.GameInteropProvider.HookFromAddress<PhysicsSkipDelegate>(address, PhysicsSkip);
    }

    public bool IsAvailable => _hook is not null;

    public string? Error { get; }

    public bool IsEnabled => _hook?.IsEnabled ?? false;

    public void SetEnabled(bool enabled)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_hook is null)
            return;

        if (enabled)
            _hook.Enable();
        else
            _hook.Disable();
    }

    public void RecalculateExpectedFrametime(float targetFps)
    {
        var fps = Math.Clamp(targetFps, PhysicsSettings.MinTargetFps, PhysicsSettings.MaxTargetFps);
        _expectedFrameTime = (long)((1f / fps) * TimeSpan.TicksPerSecond);
    }

    /// <summary>Decides once per framework frame whether the next physics update runs.</summary>
    public void Update()
    {
        var currentTick = DateTime.Now.Ticks;
        while (currentTick > _currentSlice.EndTick)
            _currentSlice.Update(_expectedFrameTime);

        _executePhysics = _currentSlice.ShouldRunPhysics();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _hook?.Dispose();
    }

    private void PhysicsSkip(nint a1, nint a2)
    {
        if (_executePhysics)
            _hook!.Original(a1, a2);
    }

    private sealed class TimeSlice
    {
        private long _sliceLength;
        private long _startTick;
        private bool _ranPhysics;

        public TimeSlice(long startTick, long sliceLength)
        {
            _startTick = startTick;
            _sliceLength = sliceLength;
        }

        public long EndTick => _startTick + _sliceLength;

        public void Update(long sliceLength)
        {
            _startTick = EndTick + 1;
            _sliceLength = sliceLength;
            _ranPhysics = false;
        }

        public bool ShouldRunPhysics()
        {
            if (_ranPhysics)
                return false;

            _ranPhysics = true;
            return true;
        }
    }
}

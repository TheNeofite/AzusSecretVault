using System;
using System.Collections.Generic;

namespace AzusSecretVault.Dropbox;

/// <summary>
/// A frame-driven task queue replacing ECommons' TaskManager. A task returns true when it is
/// finished and false or null when it should be retried on the next frame.
/// </summary>
internal sealed class DropboxTaskQueue
{
    /// <summary>Like the original TaskManager's 60 second default time limit.</summary>
    public const int DefaultTaskTimeoutMilliseconds = 60_000;

    private readonly Queue<DropboxTask> _queue = new();
    private DropboxTask? _current;
    private long _currentStartedAt;
    private bool _stepMode;
    private bool _stepRequested;

    public bool IsBusy => _current is not null || _queue.Count > 0;
    public string CurrentTaskName => _current?.Name ?? string.Empty;
    public int NumQueuedTasks => _queue.Count + (_current is null ? 0 : 1);
    public string? LastError { get; private set; }

    public void Enqueue(Func<bool?> task, string name)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        _queue.Enqueue(new DropboxTask(task, name));
    }

    public void DelayNext(int frames)
    {
        if (frames <= 0)
            return;

        var remaining = frames;
        Enqueue(() => --remaining == 0, $"Delay {frames} frames");
    }

    public void Update()
    {
        if (_stepMode && !_stepRequested)
            return;

        _stepRequested = false;

        if (_current is null)
        {
            if (_queue.Count == 0)
                return;

            _current = _queue.Dequeue();
            _currentStartedAt = Environment.TickCount64;
        }

        var task = _current;

        // A task that keeps returning false (a missing add-on, an offer that never lands)
        // must not wedge the automation forever.
        if (Environment.TickCount64 - _currentStartedAt > DefaultTaskTimeoutMilliseconds)
        {
            LastError = $"Task '{task.Name}' timed out after {DefaultTaskTimeoutMilliseconds / 1000} seconds.";
            Abort();
            return;
        }

        try
        {
            if (task.Action() == true)
                _current = null;
        }
#pragma warning disable CA1031 // A failing task stops the queue and is reported through LastError.
        catch (Exception ex)
        {
            LastError = $"Task '{task.Name}' failed: {ex.Message}";
            _current = null;
            _queue.Clear();
        }
#pragma warning restore CA1031
    }

    /// <summary>Returns the last task failure once and clears it.</summary>
    public string? ConsumeError()
    {
        var error = LastError;
        LastError = null;
        return error;
    }

    public void Abort()
    {
        _queue.Clear();
        _current = null;
    }

    public void SetStepMode(bool enabled)
    {
        _stepMode = enabled;
        _stepRequested = false;
    }

    public void Step() => _stepRequested = true;

    private sealed record DropboxTask(Func<bool?> Action, string Name);
}

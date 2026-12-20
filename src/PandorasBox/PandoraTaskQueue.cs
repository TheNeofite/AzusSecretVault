using Dalamud.Plugin.Services;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.PandorasBox;

/// <summary>
/// The small sequential task queue the ported features need, replacing ECommons' TaskManager.
/// A step returns true when it is done, false or null to be retried on the next frame, and can
/// optionally time out. The queue is advanced from the owner's framework update.
/// </summary>
internal sealed class PandoraTaskQueue
{
    private readonly List<Step> _steps = [];
    private readonly IPluginLog _log;
    private long _stepStartedAt;

    public PandoraTaskQueue(IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
    }

    public bool IsBusy => _steps.Count > 0;

    public void Enqueue(Func<bool?> task)
    {
        ArgumentNullException.ThrowIfNull(task);
        _steps.Add(new Step(task, 0));
    }

    public void EnqueueWithTimeout(Func<bool?> task, int timeoutMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(task);
        _steps.Add(new Step(task, Math.Max(1, timeoutMilliseconds)));
    }

    public void EnqueueDelay(int milliseconds)
    {
        var wait = Math.Max(0, milliseconds);
        long? until = null;
        // Like ECommons' DelayTask, the delay starts when the step becomes current, not when it
        // is enqueued; otherwise several delays queued in one frame expire together.
        _steps.Add(new Step(() =>
        {
            until ??= Environment.TickCount64 + wait;
            return Environment.TickCount64 >= until ? true : null;
        }, 0));
    }

    /// <summary>Inserts one step directly after the step that is currently running.</summary>
    public void EnqueueNext(Func<bool?> task, int timeoutMilliseconds = 0)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (_steps.Count == 0)
            _steps.Add(new Step(task, timeoutMilliseconds));
        else
            _steps.Insert(1, new Step(task, timeoutMilliseconds));
    }

    /// <summary>
    /// Inserts steps directly after the step that is currently running, in order. Used when a
    /// running step has to finish its own sub-work before the steps queued after it execute.
    /// </summary>
    public void EnqueueNextRange(IEnumerable<Func<bool?>> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        if (_steps.Count == 0)
        {
            foreach (var task in tasks)
                Enqueue(task);
            return;
        }

        var index = 1;
        foreach (var task in tasks)
        {
            ArgumentNullException.ThrowIfNull(task);
            _steps.Insert(index++, new Step(task, 0));
        }
    }

    /// <summary>Discards every pending step, as the original TaskManager.Abort did.</summary>
    public void Abort()
    {
        _steps.Clear();
        _stepStartedAt = 0;
    }

    /// <summary>
    /// Advances the queue by exactly one step per call, like ECommons' TaskManager. A step that
    /// returns true is removed; a step that returns false or null is retried on the next call.
    /// </summary>
    public void Update()
    {
        if (_steps.Count == 0)
            return;

        if (_stepStartedAt == 0)
            _stepStartedAt = Environment.TickCount64;

        var step = _steps[0];
        if (step.TimeoutMilliseconds > 0
            && Environment.TickCount64 - _stepStartedAt > step.TimeoutMilliseconds)
        {
            _log.Debug("Pandora task timed out and was dropped.");
            if (_steps.Count > 0 && ReferenceEquals(_steps[0], step))
                _steps.RemoveAt(0);
            _stepStartedAt = 0;
            return;
        }

        bool? result;
        try
        {
            result = step.Task();
        }
#pragma warning disable CA1031 // A single failing task must not stop the queue from being advanced.
        catch (Exception ex)
        {
            _log.Error(ex, "Pandora task failed and was dropped.");
            if (_steps.Count > 0 && ReferenceEquals(_steps[0], step))
                _steps.RemoveAt(0);
            _stepStartedAt = 0;
            return;
        }
#pragma warning restore CA1031

        if (result != true)
            return;

        // A task may abort the queue or enqueue new work while it runs; only drop the step
        // that actually finished.
        if (_steps.Count > 0 && ReferenceEquals(_steps[0], step))
            _steps.RemoveAt(0);

        _stepStartedAt = 0;
    }

    private sealed record Step(Func<bool?> Task, int TimeoutMilliseconds);
}

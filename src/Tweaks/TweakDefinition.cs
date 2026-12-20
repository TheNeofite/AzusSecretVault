using AzusSecretVault.Core;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.Tweaks;

// A tweak is a lifecycle boundary: a faulty optional option must never break the module or
// the remaining options, so every callback is contained and reported.
#pragma warning disable CA1031

/// <summary>
/// One independently switchable option inside a Tweaks module. The module owns the
/// preference; the tweak owns the native resources of its active state and releases them
/// when it is disabled or suspended.
/// </summary>
internal abstract class TweakDefinition : IDisposable
{
    private readonly List<IDisposable> _resources = [];
    private readonly List<Action> _cleanupActions = [];
    private bool _enabled;
    private bool _suspended;
    private bool _active;
    private bool _disposed;

    protected TweakDefinition(ModuleContext context, JObject config)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(config);

        Context = context;
        Config = config;
        _enabled = config[nameof(Enabled)]?.Type == JTokenType.Boolean
            ? config.Value<bool>(nameof(Enabled))
            : DefaultEnabled;
    }

    /// <summary>Stable id, also used as the settings key.</summary>
    public abstract string Id { get; }

    /// <summary>User-facing name.</summary>
    public abstract string Name { get; }

    /// <summary>Short explanation shown as a tooltip.</summary>
    public abstract string Description { get; }

    /// <summary>Whether the tweak starts enabled when no preference was stored yet.</summary>
    public virtual bool DefaultEnabled => false;

    /// <summary>Whether the tweak has extra settings below its toggle.</summary>
    public virtual bool HasSettings => false;

    protected ModuleContext Context { get; }

    public JObject Config { get; }

    public bool Enabled => _enabled;

    public bool Active => _active;

    /// <summary>Changes the stored preference and applies it immediately.</summary>
    public void SetEnabled(bool enabled)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _enabled = enabled;
        Config[nameof(Enabled)] = enabled;
        Sync();
    }

    /// <summary>Disables the tweak without changing its preference, e.g. while a source plugin is loaded.</summary>
    public void SetSuspended(bool suspended)
    {
        _suspended = suspended;
        Sync();
    }

    /// <summary>Draws the tweak's own settings while it is active.</summary>
    public virtual void DrawSettings()
    {
    }

    /// <summary>
    /// Handles a module command that belongs to this tweak. Returns true when the verb and
    /// arguments were handled. Only active tweaks are asked.
    /// </summary>
    public virtual bool TryExecuteCommand(string verb, string arguments) => false;

    /// <summary>Tracks a resource that is released when the tweak is disabled.</summary>
    protected void Track(IDisposable resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        _resources.Add(resource);
    }

    /// <summary>Registers a non-disposable cleanup action for the active tweak.</summary>
    protected void OnCleanup(Action cleanup)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        _cleanupActions.Add(cleanup);
    }

    /// <summary>Persists the module settings after a tweak-side change.</summary>
    protected void SaveConfig() => Context.SaveSettings();

    protected abstract void OnEnable();

    protected abstract void OnDisable();

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _suspended = true;
        if (_active)
        {
            _active = false;
            try
            {
                OnDisable();
            }
            catch (Exception ex)
            {
                Context.PluginLog.Error(ex, $"Tweak '{Id}' failed to disable.");
            }

            ReleaseResources();
        }
    }

    private void Sync()
    {
        if (_disposed)
            return;

        var shouldRun = _enabled && !_suspended;
        if (shouldRun == _active)
            return;

        if (shouldRun)
        {
            _active = true;
            try
            {
                OnEnable();
            }
            catch (Exception ex)
            {
                _active = false;
                Context.PluginLog.Error(ex, $"Tweak '{Id}' failed to enable.");
                ReleaseResources();

                // Like the original, a tweak that failed to start is not left enabled;
                // otherwise the interface would show it as on while nothing runs.
                _enabled = false;
                Config[nameof(Enabled)] = false;
            }

            return;
        }

        _active = false;
        try
        {
            OnDisable();
        }
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, $"Tweak '{Id}' failed to disable.");
        }
        finally
        {
            ReleaseResources();
        }
    }

    private void ReleaseResources()
    {
        for (var i = _cleanupActions.Count - 1; i >= 0; i--)
        {
            try
            {
                _cleanupActions[i]();
            }
            catch (Exception ex)
            {
                Context.PluginLog.Error(ex, $"Tweak '{Id}' cleanup failed.");
            }
        }

        _cleanupActions.Clear();

        for (var i = _resources.Count - 1; i >= 0; i--)
        {
            try
            {
                _resources[i].Dispose();
            }
            catch (Exception ex)
            {
                Context.PluginLog.Error(ex, $"Tweak '{Id}' resource cleanup failed.");
            }
        }

        _resources.Clear();
    }
}

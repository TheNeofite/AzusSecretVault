using AzusSecretVault.Core;
using Dalamud.Plugin.Ipc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.FateToolkit;

#pragma warning disable CA1031 // An absent IPC provider must not break the tracker.

/// <summary>
/// Optional IPC bridges to the plugins the upstream Fate Tool Kit integrates with. Every call
/// is guarded: the FATE tracker works without any of them, and automation only uses what is
/// actually loaded.
/// </summary>
internal sealed unsafe class FateToolkitIpc
{
    private readonly ModuleContext _context;
    private readonly ICallGateSubscriber<bool>? _navReady;
    private readonly ICallGateSubscriber<bool>? _navIsRunning;
    private readonly ICallGateSubscriber<bool>? _navPathfindInProgress;
    private readonly ICallGateSubscriber<object>? _navStop;
    private readonly ICallGateSubscriber<Vector3, bool, bool>? _navPathfindAndMoveTo;
    private readonly ICallGateSubscriber<string>? _bossModGetActive;
    private readonly ICallGateSubscriber<string, bool>? _bossModSetActive;
    private readonly ICallGateSubscriber<bool>? _bossModClearActive;
    private readonly ICallGateSubscriber<Vector3, float, bool, bool>? _bossModGenerate;
    private readonly ICallGateSubscriber<System.Threading.Tasks.TaskStatus>? _bossModGenerationStatus;
    private readonly ICallGateSubscriber<bool>? _bossModHasTempMap;
    private readonly ICallGateSubscriber<bool>? _bossModClearTempMap;
    private readonly ICallGateSubscriber<bool>? _lifestreamIsBusy;
    private readonly ICallGateSubscriber<string, object>? _lifestreamExecute;
    private readonly ICallGateSubscriber<bool>? _bossModAiEnabled;
    private readonly ICallGateSubscriber<IReadOnlyList<string>, bool, object>? _bossModConfiguration;

    public FateToolkitIpc(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        var ipc = context.PluginInterface;
        _navReady = ipc.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");
        _navIsRunning = ipc.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
        _navPathfindInProgress = ipc.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
        _navStop = ipc.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
        _navPathfindAndMoveTo = ipc.GetIpcSubscriber<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo");
        _bossModGetActive = ipc.GetIpcSubscriber<string>("BossMod.Presets.GetActive");
        _bossModSetActive = ipc.GetIpcSubscriber<string, bool>("BossMod.Presets.SetActive");
        _bossModClearActive = ipc.GetIpcSubscriber<bool>("BossMod.Presets.ClearActive");
        _bossModGenerate = ipc.GetIpcSubscriber<Vector3, float, bool, bool>("BossMod.ObstacleMap.Generate");
        _bossModGenerationStatus = ipc.GetIpcSubscriber<System.Threading.Tasks.TaskStatus>("BossMod.ObstacleMap.GetGenerationStatus");
        _bossModHasTempMap = ipc.GetIpcSubscriber<bool>("BossMod.ObstacleMap.HasTempMap");
        _bossModClearTempMap = ipc.GetIpcSubscriber<bool>("BossMod.ObstacleMap.ClearTempMap");
        _lifestreamIsBusy = ipc.GetIpcSubscriber<bool>("Lifestream.IsBusy");
        _lifestreamExecute = ipc.GetIpcSubscriber<string, object>("Lifestream.ExecuteCommand");
        _bossModAiEnabled = ipc.GetIpcSubscriber<bool>("BossMod.AI.IsEnabled");
        _bossModConfiguration = ipc.GetIpcSubscriber<IReadOnlyList<string>, bool, object>("BossMod.Configuration");
    }

    public bool NavmeshAvailable => IsPluginLoaded("vnavmesh") && _navReady is not null && _navPathfindAndMoveTo is not null;

    public bool BossModAvailable => IsPluginLoaded("BossMod") && _bossModSetActive is not null;

    public bool LifestreamAvailable => IsPluginLoaded("Lifestream") && _lifestreamExecute is not null;

    private bool IsPluginLoaded(string internalName)
        => _context.PluginInterface.InstalledPlugins.Any(plugin =>
            plugin.IsLoaded && string.Equals(plugin.InternalName, internalName, StringComparison.Ordinal));

    public bool NavReady()
    {
        try
        {
            return _navReady?.InvokeFunc() ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool NavIsRunning()
    {
        try
        {
            return _navIsRunning?.InvokeFunc() ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool NavPathfindInProgress()
    {
        try
        {
            return _navPathfindInProgress?.InvokeFunc() ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool PathfindAndMoveTo(Vector3 destination, bool fly)
    {
        if (!NavmeshAvailable)
            return false;

        try
        {
            return _navPathfindAndMoveTo!.InvokeFunc(destination, fly);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void StopNavigation()
    {
        try
        {
            _navStop?.InvokeAction();
        }
        catch (Exception)
        {
        }
    }

    public string? BossModActivePreset()
    {
        try
        {
            return _bossModGetActive?.InvokeFunc();
        }
        catch (Exception)
        {
            return null;
        }
    }

    public bool BossModSetActive(string preset)
    {
        if (!BossModAvailable)
            return false;

        try
        {
            return _bossModSetActive!.InvokeFunc(preset);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void BossModClearActive()
    {
        try
        {
            _bossModClearActive?.InvokeFunc();
        }
        catch (Exception)
        {
        }
    }

    public bool BossModGenerateObstacleMap(Vector3 center, float radius)
    {
        if (!BossModAvailable || _bossModGenerate is null)
            return false;

        try
        {
            return _bossModGenerate.InvokeFunc(center, radius, false);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public System.Threading.Tasks.TaskStatus BossModGenerationStatus()
    {
        try
        {
            return _bossModGenerationStatus?.InvokeFunc() ?? System.Threading.Tasks.TaskStatus.Canceled;
        }
        catch (Exception)
        {
            return System.Threading.Tasks.TaskStatus.Canceled;
        }
    }

    /// <summary>Whether BossMod's AI mode is currently enabled.</summary>
    public bool BossModAiEnabled()
    {
        try
        {
            return _bossModAiEnabled?.InvokeFunc() ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Turns BossMod's AI mode on or off through its configuration IPC.</summary>
    public bool SetBossModAi(bool enabled)
    {
        if (_bossModConfiguration is null)
            return false;

        try
        {
            _bossModConfiguration.InvokeFunc(["AIConfig", "Enabled", enabled ? "true" : "false"], true);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool BossModHasTempMap()
    {
        try
        {
            return _bossModHasTempMap?.InvokeFunc() ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool BossModClearTempMap()
    {
        try
        {
            return _bossModClearTempMap?.InvokeFunc() ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool LifestreamBusy()
    {
        try
        {
            return _lifestreamIsBusy?.InvokeFunc() ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool LifestreamExecute(string command)
    {
        if (!LifestreamAvailable || string.IsNullOrWhiteSpace(command))
            return false;

        try
        {
            _lifestreamExecute!.InvokeAction(command);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

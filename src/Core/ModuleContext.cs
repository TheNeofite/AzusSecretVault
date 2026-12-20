using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Addon.Events;
using Dalamud.Game.Agent;
using Dalamud.Game.Agent.AgentArgTypes;
using Dalamud.Game.ClientState;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace AzusSecretVault.Core;

/// <summary>
/// Services and resources made available to one active module.
/// </summary>
/// <remarks>
/// Event sources are deliberately not exposed directly. Modules use the subscription helpers
/// below, which register the matching unsubscribe operation with this context. The manager
/// disposes the context after stopping the module, so a disabled module cannot leave a callback
/// behind. Services without lifecycle events are exposed directly.
/// </remarks>
public sealed class ModuleContext : IDisposable
{
    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commandManager;
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly ICondition _condition;
    private readonly IAddonLifecycle? _addonLifecycle;
    private readonly IAgentLifecycle? _agentLifecycle;
    private readonly IDutyState? _dutyState;
    private readonly Func<bool> _saveConfiguration;
    private readonly List<Action> _cleanupActions = [];
    private readonly List<IDisposable> _disposables = [];
    private bool _disposed;

    public ModuleContext(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IFramework framework,
        IClientState clientState,
        IPluginLog pluginLog,
        IDataManager dataManager,
        IObjectTable objectTable,
        IGameGui gameGui,
        ITextureProvider textureProvider,
        ICondition condition,
        ITargetManager targetManager,
        ISigScanner sigScanner,
        IGameInteropProvider gameInteropProvider,
        IChatGui chatGui,
        INotificationManager notificationManager,
        IContextMenu contextMenu,
        IDtrBar dtrBar,
        Func<bool> saveConfiguration,
        ModuleConfiguration configuration,
        IAddonLifecycle? addonLifecycle = null,
        IAgentLifecycle? agentLifecycle = null,
        IDutyState? dutyState = null,
        IGameConfig? gameConfig = null,
        IAddonEventManager? addonEventManager = null)
    {
        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _framework = framework;
        _clientState = clientState;
        _condition = condition;
        _addonLifecycle = addonLifecycle;
        _agentLifecycle = agentLifecycle;
        _dutyState = dutyState;
        GameConfig = gameConfig;
        AddonEventManager = addonEventManager;
        _saveConfiguration = saveConfiguration;
        PluginLog = pluginLog;
        DataManager = dataManager;
        ObjectTable = objectTable;
        GameGui = gameGui;
        TextureProvider = textureProvider;
        Condition = condition;
        TargetManager = targetManager;
        SigScanner = sigScanner;
        GameInteropProvider = gameInteropProvider;
        ChatGui = chatGui;
        NotificationManager = notificationManager;
        ContextMenu = contextMenu;
        DtrBar = dtrBar;
        Configuration = configuration;
    }

    public IPluginLog PluginLog { get; }
    public ICommandManager CommandManager => _commandManager;
    public IDataManager DataManager { get; }
    public IObjectTable ObjectTable { get; }
    public IGameGui GameGui { get; }
    public ITextureProvider TextureProvider { get; }
    public ICondition Condition { get; }
    public ITargetManager TargetManager { get; }
    public ISigScanner SigScanner { get; }
    public IGameInteropProvider GameInteropProvider { get; }
    public IChatGui ChatGui { get; }
    public INotificationManager NotificationManager { get; }
    public IContextMenu ContextMenu { get; }
    public IDtrBar DtrBar { get; }

    /// <summary>The agent lifecycle service, when the host provides it.</summary>
    public IAgentLifecycle? AgentLifecycle => _agentLifecycle;

    /// <summary>The duty state service, when the host provides it.</summary>
    public IDutyState? DutyState => _dutyState;

    /// <summary>The game configuration service, when the host provides it.</summary>
    public IGameConfig? GameConfig { get; }

    /// <summary>The add-on event manager, when the host provides it.</summary>
    public IAddonEventManager? AddonEventManager { get; }

    /// <summary>The framework service, for module code that schedules framework-thread work.</summary>
    public IFramework Framework => _framework;

    /// <summary>The current framework update duration used by frame-driven modules.</summary>
    public TimeSpan UpdateDelta => _framework.UpdateDelta;

    /// <summary>Whether the caller is running on Dalamud's framework update thread.</summary>
    public bool IsInFrameworkUpdateThread => _framework.IsInFrameworkUpdateThread;

    /// <summary>Runs an action on Dalamud's framework update thread.</summary>
    public Task RunOnFrameworkThread(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _framework.RunOnFrameworkThread(action);
    }

    /// <summary>The full path of the plugin assembly.</summary>
    public string AssemblyLocation => _pluginInterface.AssemblyLocation.FullName;

    /// <summary>The host plugin interface for module-specific IPC subscriptions.</summary>
    public IDalamudPluginInterface PluginInterface => _pluginInterface;

    /// <summary>
    /// Persists the vault configuration immediately after a module-side change.
    /// </summary>
    /// <returns>True when the configuration was written successfully.</returns>
    public bool SaveSettings() => _saveConfiguration();

    /// <summary>Whether a character is logged in.</summary>
    public bool IsLoggedIn => _clientState.IsLoggedIn;

    /// <summary>Whether the player is currently in a PvP area.</summary>
    public bool IsPvP => _clientState.IsPvP;

    /// <summary>Whether the game is in group pose.</summary>
    public bool IsGPosing => _clientState.IsGPosing;

    /// <summary>The current territory id.</summary>
    public ushort TerritoryType => (ushort)_clientState.TerritoryType;

    /// <summary>This module's persisted state, including its isolated settings object.</summary>
    public ModuleConfiguration Configuration { get; }

    /// <summary>The module's settings object. Modules own the keys inside it.</summary>
    public JObject Settings => Configuration.Settings;

    /// <summary>Subscribes to framework updates and automatically unsubscribes on cleanup.</summary>
    public IDisposable SubscribeFrameworkUpdate(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ObjectDisposedException.ThrowIf(_disposed, this);

        IFramework.OnUpdateDelegate handler = _ => Guard("framework update", callback);
        _framework.Update += handler;
        var subscription = new CallbackSubscription(() => _framework.Update -= handler);
        Track(subscription);
        return subscription;
    }

    /// <summary>Subscribes to game condition changes and automatically unsubscribes on cleanup.</summary>
    public IDisposable SubscribeConditionChange(Action<Dalamud.Game.ClientState.Conditions.ConditionFlag, bool> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ObjectDisposedException.ThrowIf(_disposed, this);

        ICondition.ConditionChangeDelegate handler =
            (flag, value) => Guard("condition change", () => callback(flag, value));
        _condition.ConditionChange += handler;
        var subscription = new CallbackSubscription(() => _condition.ConditionChange -= handler);
        Track(subscription);
        return subscription;
    }

    /// <summary>Subscribes to an add-on lifecycle event and unregisters automatically on cleanup.</summary>
    public IDisposable SubscribeAddonEvent(AddonEvent eventType, string addonName, Action<AddonEvent, AddonArgs> callback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(addonName);
        ArgumentNullException.ThrowIfNull(callback);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var lifecycle = _addonLifecycle
            ?? throw new InvalidOperationException("The add-on lifecycle service is unavailable.");
        IAddonLifecycle.AddonEventDelegate handler =
            (type, args) => Guard("add-on event", () => callback(type, args));
        lifecycle.RegisterListener(eventType, addonName, handler);
        var subscription = new CallbackSubscription(() => lifecycle.UnregisterListener(eventType, addonName, handler));
        Track(subscription);
        return subscription;
    }

    /// <summary>Subscribes to an agent lifecycle event and unregisters automatically on cleanup.</summary>
    public IDisposable SubscribeAgentEvent(
        AgentEvent eventType,
        AgentId agentId,
        Action<AgentEvent, AgentArgs> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var lifecycle = _agentLifecycle
            ?? throw new InvalidOperationException("The agent lifecycle service is unavailable.");
        IAgentLifecycle.AgentEventDelegate handler =
            (type, args) => Guard("agent event", () => callback(type, args));
        lifecycle.RegisterListener(eventType, agentId, handler);
        var subscription = new CallbackSubscription(() => lifecycle.UnregisterListener(eventType, agentId, handler));
        Track(subscription);
        return subscription;
    }

    /// <summary>Subscribes to login events and automatically unsubscribes on cleanup.</summary>
    public IDisposable SubscribeLogin(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ObjectDisposedException.ThrowIf(_disposed, this);

        Action handler = () => Guard("login", callback);
        _clientState.Login += handler;
        var subscription = new CallbackSubscription(() => _clientState.Login -= handler);
        Track(subscription);
        return subscription;
    }

    /// <summary>Subscribes to logout events and automatically unsubscribes on cleanup.</summary>
    public IDisposable SubscribeLogout(Action<int, int> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ObjectDisposedException.ThrowIf(_disposed, this);

        IClientState.LogoutDelegate handler = (type, code) => Guard("logout", () => callback(type, code));
        _clientState.Logout += handler;
        var subscription = new CallbackSubscription(() => _clientState.Logout -= handler);
        Track(subscription);
        return subscription;
    }

    /// <summary>Subscribes to active-plugin changes and automatically unsubscribes on cleanup.</summary>
    public IDisposable SubscribeActivePluginsChanged(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ObjectDisposedException.ThrowIf(_disposed, this);

        IDalamudPluginInterface.ActivePluginsChangedDelegate handler =
            _ => Guard("active plugins changed", callback);
        _pluginInterface.ActivePluginsChanged += handler;
        var subscription = new CallbackSubscription(() => _pluginInterface.ActivePluginsChanged -= handler);
        Track(subscription);
        return subscription;
    }

    /// <summary>Subscribes to territory changes and automatically unsubscribes on cleanup.</summary>
    public IDisposable SubscribeTerritoryChanged(Action<uint> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ObjectDisposedException.ThrowIf(_disposed, this);

        Action<uint> handler = territory => Guard("territory changed", () => callback(territory));
        _clientState.TerritoryChanged += handler;
        var subscription = new CallbackSubscription(() => _clientState.TerritoryChanged -= handler);
        Track(subscription);
        return subscription;
    }

    /// <summary>Subscribes to Dalamud draw callbacks and automatically unsubscribes on cleanup.</summary>
    public IDisposable SubscribeUiDraw(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ObjectDisposedException.ThrowIf(_disposed, this);

        Action handler = () => Guard("UI draw", callback);
        _pluginInterface.UiBuilder.Draw += handler;
        var subscription = new CallbackSubscription(() => _pluginInterface.UiBuilder.Draw -= handler);
        Track(subscription);
        return subscription;
    }

    /// <summary>
    /// Runs a module callback and contains any failure, so an optional module can never
    /// terminate Dalamud or the game's frame loop.
    /// </summary>
    private void Guard(string source, Action callback)
    {
#pragma warning disable CA1031 // A module callback must never escape into Dalamud's frame loop.
        try
        {
            callback();
        }
        catch (Exception ex)
        {
            try
            {
                PluginLog.Error(ex, $"A module callback failed ({source}).");
            }
            catch (Exception)
            {
                // Logging must not hide the original callback failure.
            }
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Registers a module command and removes it automatically on cleanup.
    /// Returns null when the command is already registered by another plugin.
    /// </summary>
    public IDisposable? TryRegisterCommand(string command, CommandInfo commandInfo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(commandInfo);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_commandManager.AddHandler(command, commandInfo))
            return null;

        var subscription = new CallbackSubscription(() => _commandManager.RemoveHandler(command));
        Track(subscription);
        return subscription;
    }

    /// <summary>Registers a disposable resource for automatic cleanup.</summary>
    public void Track(IDisposable disposable)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(disposable);
        _disposables.Add(disposable);
    }

    /// <summary>Registers an event-unsubscription callback for automatic cleanup.</summary>
    public void OnDispose(Action cleanup)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(cleanup);
        _cleanupActions.Add(cleanup);
    }

    /// <summary>
    /// Contains all cleanup failures. The module manager checks this after disposal so a
    /// failed cleanup remains visible and prevents an unsafe restart.
    /// </summary>
    public AggregateException? CleanupError { get; private set; }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        var errors = new List<Exception>();

        // Cleanup is the final safety net for module-owned resources. One broken resource must
        // not prevent the remaining resources from being released.
#pragma warning disable CA1031
        for (var i = _cleanupActions.Count - 1; i >= 0; i--)
        {
            try
            {
                _cleanupActions[i]();
            }
            catch (Exception ex)
            {
                errors.Add(ex);
                LogCleanupError(ex, "A module cleanup callback failed");
            }
        }

        for (var i = _disposables.Count - 1; i >= 0; i--)
        {
            try
            {
                _disposables[i].Dispose();
            }
            catch (Exception ex)
            {
                errors.Add(ex);
                LogCleanupError(ex, "A module disposable resource failed to clean up");
            }
        }
#pragma warning restore CA1031

        if (errors.Count > 0)
            CleanupError = new AggregateException("One or more module resources failed to clean up.", errors);

        _cleanupActions.Clear();
        _disposables.Clear();
    }

    private void LogCleanupError(Exception exception, string message)
    {
        try
        {
            PluginLog.Error(exception, message);
        }
#pragma warning disable CA1031
        catch (Exception)
        {
            // Logging must never interrupt the remaining cleanup operations.
        }
#pragma warning restore CA1031
    }

    /// <summary>An idempotent event/command subscription.</summary>
    private sealed class CallbackSubscription : IDisposable
    {
        private Action? _unsubscribe;

        public CallbackSubscription(Action unsubscribe) => _unsubscribe = unsubscribe;

        public void Dispose() => Interlocked.Exchange(ref _unsubscribe, null)?.Invoke();
    }
}

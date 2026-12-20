using AzusSecretVault.Commands;
using AzusSecretVault.Cammy;
using AzusSecretVault.Core;
using AzusSecretVault.DebugTools;
using AzusSecretVault.UI;
using clib;
using Dalamud.Game.ClientState;
using Dalamud.Game.Addon.Events;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using System;
using System.Linq;

namespace AzusSecretVault;

public sealed class Plugin : IDalamudPlugin, IDisposable, IModuleManagerHost
{
    public const string DisplayName = "Azu's Secret Vault";

#pragma warning disable CA1822 // IDalamudPlugin requires an instance property.
    public string Name => DisplayName;
#pragma warning restore CA1822
    public static Plugin Instance { get; private set; } = null!;

    public static IDalamudPluginInterface PluginInterface => Instance._pluginInterface;
    public static ICommandManager CommandManager => Instance._commandManager;
    public static IFramework Framework => Instance._framework;
    public static IClientState ClientState => Instance._clientState;
    public static IPluginLog PluginLog => Instance._pluginLog;
    public static IDataManager DataManager => Instance._dataManager;
    public static IObjectTable ObjectTable => Instance._objectTable;
    public static IGameGui GameGui => Instance._gameGui;
    public static ITextureProvider TextureProvider => Instance._textureProvider;
    public static IChatGui ChatGui => Instance._chatGui;
    public static ITargetManager TargetManager => Instance._targetManager;
    public static IAddonLifecycle AddonLifecycle => Instance._addonLifecycle;
    public static IGameInteropProvider GameInteropProvider => Instance._gameInteropProvider;
    public static IGameInventory GameInventory => Instance._gameInventory;

    public static Configuration Config { get; private set; } = null!;
    public static ModuleManager ModuleManager { get; private set; } = null!;
    public static bool InConfig { get; set; }

    private static readonly string[] ConfigCommands = { "/azusvault", "/azv", "/vault" };

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commandManager;
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly IPluginLog _pluginLog;
    private readonly IDataManager _dataManager;
    private readonly IObjectTable _objectTable;
    private readonly IGameGui _gameGui;
    private readonly ITextureProvider _textureProvider;
    private readonly ICondition _condition;
    private readonly ITargetManager _targetManager;
    private readonly ISigScanner _sigScanner;
    private readonly IGameInteropProvider _gameInteropProvider;
    private readonly IChatGui _chatGui;
    private readonly INotificationManager _notificationManager;
    private readonly IContextMenu _contextMenu;
    private readonly IDtrBar _dtrBar;
    private readonly IAddonLifecycle _addonLifecycle;
    private readonly IAgentLifecycle _agentLifecycle;
    private readonly IDutyState _dutyState;
    private readonly IGameConfig _gameConfig;
    private readonly IAddonEventManager _addonEventManager;
    private readonly IGameInventory _gameInventory;
    private readonly List<string> _registeredCommands = [];
    private bool _activePluginsChangedRegistered;
    private bool _frameworkUpdateRegistered;
    private bool _modulesStarted;
    private bool _clibInitialized;
    private bool _disposed;

    public Plugin(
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
        IAddonLifecycle addonLifecycle,
        IAgentLifecycle agentLifecycle,
        IDutyState dutyState,
        IGameConfig gameConfig,
        IAddonEventManager addonEventManager,
        IGameInventory gameInventory)
    {
        Instance = this;
        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _framework = framework;
        _clientState = clientState;
        _pluginLog = pluginLog;
        _dataManager = dataManager;
        _objectTable = objectTable;
        _gameGui = gameGui;
        _textureProvider = textureProvider;
        _condition = condition;
        _targetManager = targetManager;
        _sigScanner = sigScanner;
        _gameInteropProvider = gameInteropProvider;
        _chatGui = chatGui;
        _notificationManager = notificationManager;
        _contextMenu = contextMenu;
        _dtrBar = dtrBar;
        _addonLifecycle = addonLifecycle;
        _agentLifecycle = agentLifecycle;
        _dutyState = dutyState;
        _gameConfig = gameConfig;
        _addonEventManager = addonEventManager;
        _gameInventory = gameInventory;

        var uiEventsRegistered = false;

        try
        {
            Config = _pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
            if (Config.Version < Configuration.CurrentVersion)
            {
                Config.Migrate();
                Config.Save();
            }
            else
            {
                Config.Normalize();
            }

            _pluginInterface.ActivePluginsChanged += OnActivePluginsChanged;
            _activePluginsChangedRegistered = true;

            // clib provides the task engine used by the Fate Tool Kit module. Only the
            // automation module is initialized; the item and sheet services stay off.
            CLibMain.Init(pluginInterface, this, CLibModule.Automation);
            _clibInitialized = true;

            ModuleManager = new ModuleManager(Config, CreateModuleContext, this);
            foreach (var registration in ModuleCatalog.CreateRegistrations())
                ModuleManager.Register(registration);

            // Dalamud can instantiate a plugin outside the game's main thread (for example while
            // reloading a dev plugin). Module initialization touches native game state, hooks
            // and main-thread-only Dalamud services, so recovery and startup are deferred to
            // the first framework update.
            _framework.Update += OnFrameworkUpdate;
            _frameworkUpdateRegistered = true;

            var commandRouter = new VaultCommandRouter(
                ModuleManager,
                VaultUi.Open,
                VaultUi.ShowModules,
                VaultUi.ShowModule,
                message => _chatGui.Print($"[{DisplayName}] {message}"),
                message => _chatGui.PrintError($"[{DisplayName}] {message}"));

            foreach (var command in ConfigCommands)
            {
                var registered = _commandManager.AddHandler(command,
                    new CommandInfo((_, _) => VaultUi.Toggle())
                    {
                        // Only the primary command is listed; the aliases would repeat the same entry.
                        HelpMessage = command == ConfigCommands[0]
                            ? "Toggle Azu's Secret Vault settings. Aliases: /azv, /vault"
                            : "Toggle Azu's Secret Vault settings.",
                        ShowInHelp = command == ConfigCommands[0],
                    });

                if (!registered)
                {
                    _pluginLog.Warning(
                        $"Could not register chat command '{command}'. Another plugin may already use it.");
                    continue;
                }

                _registeredCommands.Add(command);
            }

            if (_commandManager.AddHandler("/azu",
                    new CommandInfo((_, arguments) => commandRouter.Execute(arguments))
                    {
                        HelpMessage = "Manage Azu's Secret Vault modules. Use /azu help for commands.",
                        ShowInHelp = true,
                    }))
            {
                _registeredCommands.Add("/azu");
            }
            else
            {
                _pluginLog.Warning(
                    "Could not register chat command '/azu'. Another plugin may already use it.");
            }

            _pluginInterface.UiBuilder.OpenConfigUi += OnOpenConfigUi;
            _pluginInterface.UiBuilder.Draw += VaultUi.Draw;
            uiEventsRegistered = true;

            _pluginLog.Information($"{DisplayName} loaded.");
        }
        catch
        {
            foreach (var command in _registeredCommands)
                _commandManager.RemoveHandler(command);

            if (uiEventsRegistered)
            {
                _pluginInterface.UiBuilder.Draw -= VaultUi.Draw;
                _pluginInterface.UiBuilder.OpenConfigUi -= OnOpenConfigUi;
            }

            if (_activePluginsChangedRegistered)
            {
                _pluginInterface.ActivePluginsChanged -= OnActivePluginsChanged;
                _activePluginsChangedRegistered = false;
            }

            if (_frameworkUpdateRegistered)
            {
                _framework.Update -= OnFrameworkUpdate;
                _frameworkUpdateRegistered = false;
            }

            ModuleManager?.Dispose();
            SaveConfiguration();

            if (_clibInitialized)
            {
                CLibMain.Dispose();
                _clibInitialized = false;
            }

            Instance = null!;
            Config = null!;
            ModuleManager = null!;
            throw;
        }
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        if (_disposed)
            return;

        _framework.Update -= OnFrameworkUpdate;
        _frameworkUpdateRegistered = false;
        _modulesStarted = true;

        // KamiToolKit is shared by several modules; start it once before any module runs.
        KamiToolKitHost.Initialize(_pluginInterface, _pluginLog);

        try
        {
            TryRecoverCollisionPatch();
        }
#pragma warning disable CA1031 // Recovery failures must remain visible without breaking the framework thread.
        catch (Exception ex)
        {
            _pluginLog.Error(ex, "Failed to process the camera collision recovery state during startup.");
        }
#pragma warning restore CA1031

        try
        {
            ModuleManager.Start();
        }
#pragma warning disable CA1031 // A host-level startup failure must never escape into Dalamud's frame loop.
        catch (Exception ex)
        {
            _pluginLog.Error(ex, "Failed to start Azu's Secret Vault modules.");
        }
#pragma warning restore CA1031
    }

    private void OnActivePluginsChanged(IActivePluginsChangedEventArgs _)
    {
        if (_disposed || !_modulesStarted)
            return;

        try
        {
            TryRecoverCollisionPatch();
        }
#pragma warning disable CA1031 // Recovery failures must remain visible without breaking Dalamud.
        catch (Exception ex)
        {
            _pluginLog.Error(ex, "Failed to process the camera collision recovery state after a plugin change.");
        }
#pragma warning restore CA1031
    }

    private void TryRecoverCollisionPatch()
    {
        var originalCammyActive = _pluginInterface.InstalledPlugins.Any(plugin =>
            plugin.IsLoaded
            && string.Equals(plugin.InternalName, "Cammy", StringComparison.OrdinalIgnoreCase));
        if (originalCammyActive)
            return;

        var moduleConfiguration = Config.GetOrCreateModule("cammy-camera");
        if (!CammyPatchRecovery.TryRestore(
                moduleConfiguration,
                SaveConfiguration,
                out var error))
        {
            _pluginLog.Error(
                new InvalidOperationException(error),
                "The camera collision recovery state could not be restored.");
        }
    }

    private ModuleContext CreateModuleContext(ModuleConfiguration moduleConfiguration)
        => new(
            _pluginInterface,
            _commandManager,
            _framework,
            _clientState,
            _pluginLog,
            _dataManager,
            _objectTable,
            _gameGui,
            _textureProvider,
            _condition,
            _targetManager,
            _sigScanner,
            _gameInteropProvider,
            _chatGui,
            _notificationManager,
            _contextMenu,
            _dtrBar,
            () => SaveConfiguration(),
            moduleConfiguration,
            _addonLifecycle,
            _agentLifecycle,
            _dutyState,
            _gameConfig,
            _addonEventManager);

    private static void OnOpenConfigUi() => InConfig = true;

    /// <summary>Saves the configuration immediately and reports failures visibly.</summary>
    public static bool SaveConfiguration()
    {
        // Saving must never crash the game, and every caller is a lifecycle/UI boundary.
#pragma warning disable CA1031
        try
        {
            Config.Save();
            return true;
        }
        catch (Exception ex)
        {
            try
            {
                PluginLog.Error(ex, "Failed to save the vault configuration");
            }
            catch (Exception)
            {
                // Logging must not hide the original persistence failure.
            }

            try
            {
                Instance._notificationManager.AddNotification(new Notification
                {
                    Type = NotificationType.Error,
                    Title = "Azu's Secret Vault",
                    Content = "The latest settings could not be saved. See the Dalamud log for details.",
                    InitialDuration = TimeSpan.FromSeconds(6),
                });
            }
            catch (Exception)
            {
                // A notification service failure must not interrupt the game.
            }

            return false;
        }
#pragma warning restore CA1031
    }

    public static void LogDebug(string message)
    {
        if (Config?.LogDebug ?? false)
            PluginLog.Debug(message);
    }

    void IModuleManagerHost.LogDebug(string message) => LogDebug(message);

    void IModuleManagerHost.LogError(Exception exception, string message)
        => PluginLog.Error(exception, message);

    void IModuleManagerHost.SaveConfiguration() => SaveConfiguration();

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        foreach (var command in _registeredCommands)
            _commandManager.RemoveHandler(command);
        _registeredCommands.Clear();

        _pluginInterface.UiBuilder.Draw -= VaultUi.Draw;
        _pluginInterface.UiBuilder.OpenConfigUi -= OnOpenConfigUi;
        if (_activePluginsChangedRegistered)
        {
            _pluginInterface.ActivePluginsChanged -= OnActivePluginsChanged;
            _activePluginsChangedRegistered = false;
        }

        if (_frameworkUpdateRegistered)
        {
            _framework.Update -= OnFrameworkUpdate;
            _frameworkUpdateRegistered = false;
        }

        ModuleManager.Dispose();

        try
        {
            DebugToolsCard.Dispose();
        }
#pragma warning disable CA1031 // Debug tool cleanup must not prevent the plugin from unloading.
        catch (Exception ex)
        {
            _pluginLog.Error(ex, "The debug tools could not be disposed cleanly.");
        }
#pragma warning restore CA1031

        if (_clibInitialized)
        {
            try
            {
                CLibMain.Dispose();
            }
#pragma warning disable CA1031 // Library cleanup must not prevent the plugin from unloading.
            catch (Exception ex)
            {
                _pluginLog.Error(ex, "clib could not be disposed cleanly.");
            }
#pragma warning restore CA1031
            _clibInitialized = false;
        }

        try
        {
            KamiToolKitHost.Dispose();
        }
#pragma warning disable CA1031 // Library cleanup must not prevent the plugin from unloading.
        catch (Exception ex)
        {
            _pluginLog.Error(ex, "KamiToolKit could not be disposed cleanly.");
        }
#pragma warning restore CA1031

        SaveConfiguration();
        _pluginLog.Information($"{DisplayName} unloaded.");

        Instance = null!;
        Config = null!;
        ModuleManager = null!;
    }
}

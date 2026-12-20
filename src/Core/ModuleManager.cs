using Newtonsoft.Json.Linq;
using System.Text.RegularExpressions;

namespace AzusSecretVault.Core;

public enum ModuleRunState
{
    Inactive,
    Active,
    Error,
}

/// <summary>Runtime information for one registered module.</summary>
public sealed class ModuleRuntime
{
    internal ModuleRuntime(ModuleRegistration registration)
    {
        Registration = registration;
    }

    internal ModuleRegistration Registration { get; }
    internal ModuleContext? Context { get; set; }
    internal bool CleanupFailed { get; set; }
    internal bool CleanupBlockedOnLoad { get; set; }

    public IVaultModule? Module { get; internal set; }
    public ModuleRunState State { get; internal set; } = ModuleRunState.Inactive;
    public string? LastError { get; internal set; }
    public DateTimeOffset? ActivatedAt { get; internal set; }

    public bool IsActive => State == ModuleRunState.Active;
    public bool CanRetryAfterReload => CleanupBlockedOnLoad && !IsActive;
    public ModuleMetadata Metadata => Registration.Metadata;
}

// Module boundaries deliberately catch every exception: a faulty optional module must never
// terminate Dalamud or prevent the remaining modules from being cleaned up.
#pragma warning disable CA1031
public sealed class ModuleManager : IDisposable
{
    private static readonly Regex ModuleIdPattern = new(
        "^[a-z0-9]+(?:-[a-z0-9]+)*$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly HashSet<string> ReservedCommandNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "config",
        "settings",
        "modules",
        "enable",
        "disable",
        "restart",
        "help",
        "?",
    };

    private readonly List<ModuleRuntime> _modules = [];
    private readonly Dictionary<string, ModuleRuntime> _modulesById = new(StringComparer.Ordinal);
    private readonly Func<ModuleConfiguration, ModuleContext> _contextFactory;
    private readonly Configuration _configuration;
    private readonly IModuleManagerHost _host;
    private bool _started;
    private bool _disposed;

    public ModuleManager(
        Configuration configuration,
        Func<ModuleConfiguration, ModuleContext> contextFactory,
        IModuleManagerHost host)
    {
        _configuration = configuration;
        _contextFactory = contextFactory;
        _host = host;
    }

    public IReadOnlyList<ModuleRuntime> Modules => _modules;

    /// <summary>Registers a module. Registration does not start it.</summary>
    public void Register(ModuleRegistration registration)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(registration);
        ValidateRegistration(registration);

        if (_modulesById.ContainsKey(registration.Metadata.Id))
        {
            throw new InvalidOperationException(
                $"A module with id '{registration.Metadata.Id}' is already registered.");
        }

        ValidateCommandRegistration(registration.Metadata);
        var runtime = new ModuleRuntime(registration);
        _modules.Add(runtime);
        _modulesById.Add(registration.Metadata.Id, runtime);
    }

    /// <summary>Starts all modules whose own switch is enabled.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
            return;

        _started = true;

        foreach (var runtime in _modules)
        {
            var moduleConfig = GetOrCreateModuleConfig(runtime.Metadata);
            if (moduleConfig.CleanupBlocked)
            {
                runtime.CleanupFailed = true;
                runtime.CleanupBlockedOnLoad = true;
                runtime.State = ModuleRunState.Error;
                runtime.LastError =
                    "A previous cleanup failed. Automatic start was skipped after the plugin reload; " +
                    "explicitly enable or restart this module when it is safe to try again.";
                continue;
            }

            if (moduleConfig.Enabled)
                Activate(runtime);
        }
    }

    /// <summary>Enables or disables one module and persists the choice immediately.</summary>
    public void SetModuleEnabled(string moduleId, bool enabled)
    {
        var runtime = GetRuntime(moduleId);
        var moduleConfig = GetOrCreateModuleConfig(runtime.Metadata);

        // A cleanup failure that was already present when this plugin instance loaded requires
        // an explicit module-level action. This prevents an automatic restart while still
        // allowing the user to acknowledge the old failure after reloading the plugin.
        if (runtime.CleanupBlockedOnLoad)
            ClearLoadedCleanupBlock(runtime, moduleConfig);

        moduleConfig.Enabled = enabled;

        if (enabled)
            Activate(runtime);
        else
            Deactivate(runtime);

        _host.SaveConfiguration();
    }

    /// <summary>Enables or disables every module at once.</summary>
    public void SetAllModulesEnabled(bool enabled)
    {
        foreach (var runtime in _modules)
        {
            var moduleConfig = GetOrCreateModuleConfig(runtime.Metadata);
            if (runtime.CleanupBlockedOnLoad)
                ClearLoadedCleanupBlock(runtime, moduleConfig);

            moduleConfig.Enabled = enabled;

            if (enabled)
                Activate(runtime);
            else
                Deactivate(runtime);
        }

        _host.SaveConfiguration();
    }

    /// <summary>Restarts one module with a fresh instance.</summary>
    public void RestartModule(string moduleId)
    {
        var runtime = GetRuntime(moduleId);
        var moduleConfig = GetOrCreateModuleConfig(runtime.Metadata);
        if (runtime.CleanupBlockedOnLoad)
            ClearLoadedCleanupBlock(runtime, moduleConfig);

        var cleanupSucceeded = Deactivate(runtime);

        if (cleanupSucceeded && moduleConfig.Enabled)
            Activate(runtime);

        _host.SaveConfiguration();
    }

    /// <summary>Restarts every enabled module with fresh instances.</summary>
    public void RestartAll()
    {
        var safeToRestart = new HashSet<string>(StringComparer.Ordinal);

        foreach (var runtime in _modules)
        {
            var moduleConfig = GetOrCreateModuleConfig(runtime.Metadata);
            if (runtime.CleanupBlockedOnLoad)
                ClearLoadedCleanupBlock(runtime, moduleConfig);

            if (Deactivate(runtime))
                safeToRestart.Add(runtime.Metadata.Id);
        }

        foreach (var runtime in _modules)
        {
            var moduleConfig = GetOrCreateModuleConfig(runtime.Metadata);
            if (moduleConfig.Enabled && safeToRestart.Contains(runtime.Metadata.Id))
                Activate(runtime);
        }

        _host.SaveConfiguration();
    }

    /// <summary>
    /// Draws a module's custom settings. An exception is contained so one broken module
    /// cannot take down the settings window or the rest of the plugin.
    /// </summary>
#pragma warning disable CA1822 // Kept as a manager operation for API consistency.
    public void DrawModuleSettings(ModuleRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        if (!runtime.IsActive)
            return;

        try
        {
            var before = runtime.Context?.Settings.DeepClone() as JObject;
            runtime.Module?.DrawSettings();
            var after = runtime.Context?.Settings;

            if (before is not null && after is not null && !JToken.DeepEquals(before, after))
                _host.SaveConfiguration();
        }
        catch (Exception ex)
        {
            var cleanupSucceeded = Deactivate(runtime);
            runtime.State = ModuleRunState.Error;
            runtime.LastError = cleanupSucceeded
                ? $"The settings UI failed: {ex.Message}"
                : $"The settings UI failed: {ex.Message}; cleanup also failed. Reload the plugin before enabling it again.";

            _host.LogError(ex, $"Module '{runtime.Metadata.Id}' failed while drawing its settings");
        }
    }
#pragma warning restore CA1822

    /// <summary>
    /// Executes an active module command inside the module boundary. A command failure stops
    /// and cleans up the module, and a cleanup failure is reported through the same safety gate.
    /// </summary>
    public bool ExecuteModuleCommand(ModuleRuntime runtime, string arguments)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        if (!runtime.IsActive || runtime.Module is not IModuleCommandHandler handler)
            return false;

        try
        {
            handler.ExecuteCommand(arguments ?? string.Empty);
            return true;
        }
        catch (Exception ex)
        {
            var cleanupSucceeded = Deactivate(runtime);
            runtime.State = ModuleRunState.Error;
            runtime.LastError = cleanupSucceeded
                ? $"The module command failed: {ex.Message}"
                : $"The module command failed: {ex.Message}. Cleanup also failed. " +
                  "Reload the plugin before enabling this module again.";

            _host.LogError(ex, $"Module '{runtime.Metadata.Id}' failed while executing a command");
            return false;
        }
    }

    /// <summary>
    /// Executes a module's own open action inside the module boundary. The same failure and
    /// cleanup safety gate as for module commands applies.
    /// </summary>
    public bool ExecuteModuleOpen(ModuleRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        if (!runtime.IsActive || runtime.Module is not IModuleOpenHandler handler)
            return false;

        try
        {
            handler.Open();
            return true;
        }
        catch (Exception ex)
        {
            var cleanupSucceeded = Deactivate(runtime);
            runtime.State = ModuleRunState.Error;
            runtime.LastError = cleanupSucceeded
                ? $"The module open action failed: {ex.Message}"
                : $"The module open action failed: {ex.Message}. Cleanup also failed. " +
                  "Reload the plugin before enabling this module again.";

            _host.LogError(ex, $"Module '{runtime.Metadata.Id}' failed while opening its controls");
            return false;
        }
    }

    public ModuleRuntime GetRuntime(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        if (_modulesById.TryGetValue(moduleId, out var runtime))
            return runtime;

        throw new KeyNotFoundException($"No module with id '{moduleId}' is registered.");
    }

    /// <summary>Returns the user's persisted preference for a module.</summary>
    public bool IsModuleEnabled(string moduleId)
    {
        var runtime = GetRuntime(moduleId);
        return GetOrCreateModuleConfig(runtime.Metadata).Enabled;
    }

    private ModuleConfiguration GetOrCreateModuleConfig(ModuleMetadata metadata)
    {
        if (_configuration.Modules.TryGetValue(metadata.Id, out var existing) && existing is not null)
        {
            existing.EnsureSettings();
            return existing;
        }

        var created = _configuration.GetOrCreateModule(metadata.Id);
        created.Enabled = metadata.DefaultEnabled;
        return created;
    }

    private void Activate(ModuleRuntime runtime)
    {
        if (runtime.IsActive)
            return;

        var moduleConfig = GetOrCreateModuleConfig(runtime.Metadata);
        if (runtime.CleanupFailed || moduleConfig.CleanupBlocked)
        {
            runtime.State = ModuleRunState.Error;
            runtime.LastError = "A previous cleanup failed. Reload the plugin before enabling this module again.";
            return;
        }

        runtime.LastError = null;

        IVaultModule module;
        try
        {
            module = runtime.Registration.Factory()
                ?? throw new InvalidOperationException("The module factory returned null.");
        }
        catch (Exception ex)
        {
            runtime.State = ModuleRunState.Error;
            runtime.LastError = $"The module instance could not be created: {ex.Message}";
            _host.LogError(ex, $"Module '{runtime.Metadata.Id}' could not be created");
            return;
        }

        if (!string.Equals(module.Metadata.Id, runtime.Metadata.Id, StringComparison.Ordinal))
        {
            runtime.State = ModuleRunState.Error;
            runtime.LastError = "The module factory returned an instance with a different id.";

            try
            {
                module.Dispose();
            }
            catch (Exception disposeException)
            {
                MarkCleanupFailed(runtime);
                runtime.LastError += $" Cleanup also failed: {disposeException.Message}";
                _host.LogError(disposeException,
                    $"Module '{runtime.Metadata.Id}' failed while cleaning up an invalid instance");
            }

            _host.LogError(new InvalidOperationException(runtime.LastError),
                $"Module registration '{runtime.Metadata.Id}' is inconsistent");
            return;
        }

        ModuleContext context;
        try
        {
            context = _contextFactory(moduleConfig);
        }
        catch (Exception ex)
        {
            runtime.State = ModuleRunState.Error;
            runtime.LastError = $"The module context could not be created: {ex.Message}";
            try
            {
                module.Dispose();
            }
            catch (Exception disposeException)
            {
                MarkCleanupFailed(runtime);
                runtime.LastError += $" Cleanup also failed: {disposeException.Message}";
                _host.LogError(disposeException,
                    $"Module '{runtime.Metadata.Id}' failed while cleaning up a context error");
            }

            _host.LogError(ex, $"Module '{runtime.Metadata.Id}' context creation failed");
            return;
        }

        runtime.Module = module;
        runtime.Context = context;

        try
        {
            module.Initialize(context);
            runtime.ActivatedAt = DateTimeOffset.Now;
            runtime.State = ModuleRunState.Active;
            _host.LogDebug(
                $"Module '{runtime.Metadata.Id}' enabled. Source: {runtime.Metadata.Source.DisplayPlugin}.");
        }
        catch (Exception ex)
        {
            var cleanupErrors = StopResources(runtime);
            runtime.State = ModuleRunState.Error;
            runtime.LastError = BuildErrorMessage(
                $"Initialization failed: {ex.Message}",
                cleanupErrors);

            if (cleanupErrors.Count > 0)
                MarkCleanupFailed(runtime);

            _host.LogError(ex, $"Module '{runtime.Metadata.Id}' failed to initialize");
            LogCleanupErrors(runtime.Metadata.Id, cleanupErrors);
        }
    }

    /// <summary>Stops a module and returns whether every cleanup operation succeeded.</summary>
    private bool Deactivate(ModuleRuntime runtime)
    {
        if (runtime.Module is null && runtime.Context is null)
        {
            if (!runtime.CleanupFailed)
                runtime.State = ModuleRunState.Inactive;
            return !runtime.CleanupFailed;
        }

        var cleanupErrors = StopResources(runtime);
        if (cleanupErrors.Count == 0)
        {
            runtime.State = ModuleRunState.Inactive;
            runtime.LastError = null;
            return true;
        }

        runtime.State = ModuleRunState.Error;
        MarkCleanupFailed(runtime);
        runtime.LastError = BuildErrorMessage(
            "One or more cleanup operations failed. Reload the plugin before enabling this module again.",
            cleanupErrors);
        LogCleanupErrors(runtime.Metadata.Id, cleanupErrors);
        return false;
    }

    private static List<Exception> StopResources(ModuleRuntime runtime)
    {
        var errors = new List<Exception>();

        if (runtime.Module is not null)
        {
            try
            {
                runtime.Module.Dispose();
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        }

        if (runtime.Context is not null)
        {
            try
            {
                runtime.Context.Dispose();
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }

            if (runtime.Context.CleanupError is { } cleanupError)
                errors.Add(cleanupError);
        }

        runtime.Module = null;
        runtime.Context = null;
        runtime.ActivatedAt = null;
        return errors;
    }

    private void MarkCleanupFailed(ModuleRuntime runtime)
    {
        runtime.CleanupFailed = true;
        var moduleConfig = GetOrCreateModuleConfig(runtime.Metadata);
        moduleConfig.CleanupBlocked = true;

        try
        {
            _host.SaveConfiguration();
        }
        catch (Exception ex)
        {
            _host.LogError(ex, $"Failed to persist the cleanup block for module '{runtime.Metadata.Id}'");
        }
    }

    private static void ClearLoadedCleanupBlock(
        ModuleRuntime runtime,
        ModuleConfiguration moduleConfig)
    {
        runtime.CleanupBlockedOnLoad = false;
        runtime.CleanupFailed = false;
        runtime.State = ModuleRunState.Inactive;
        runtime.LastError = null;
        moduleConfig.CleanupBlocked = false;
    }

    private static string BuildErrorMessage(string headline, List<Exception> errors)
    {
        if (errors.Count == 0)
            return headline;

        var details = string.Join("; ", errors.Select(error => error.Message));
        return $"{headline} {details}";
    }

    private void LogCleanupErrors(string moduleId, IReadOnlyCollection<Exception> errors)
    {
        foreach (var error in errors)
            _host.LogError(error, $"Module '{moduleId}' cleanup failed");
    }

    private void ValidateCommandRegistration(ModuleMetadata metadata)
    {
        if (ReservedCommandNames.Contains(metadata.Id))
        {
            throw new ArgumentException(
                $"Module id '{metadata.Id}' conflicts with a reserved /azu command.",
                nameof(metadata));
        }

        var commandName = metadata.CommandName;
        if (string.IsNullOrWhiteSpace(commandName))
        {
            foreach (var existing in _modules)
            {
                if (string.Equals(existing.Metadata.CommandName, metadata.Id, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException(
                        $"Module id '{metadata.Id}' conflicts with an existing module command.",
                        nameof(metadata));
                }
            }

            return;
        }

        if (!ModuleIdPattern.IsMatch(commandName))
        {
            throw new ArgumentException(
                $"Module command '{commandName}' is invalid. Use lowercase kebab-case without a slash.",
                nameof(metadata));
        }

        if (ReservedCommandNames.Contains(commandName))
        {
            throw new ArgumentException(
                $"Module command '{commandName}' is reserved by the vault host.",
                nameof(metadata));
        }

        foreach (var existing in _modules)
        {
            if (string.Equals(existing.Metadata.Id, commandName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(existing.Metadata.CommandName, commandName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(existing.Metadata.CommandName, metadata.Id, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"Module command '{commandName}' conflicts with module '{existing.Metadata.Id}'.",
                    nameof(metadata));
            }
        }
    }

    private static void ValidateRegistration(ModuleRegistration registration)
    {
        var metadata = registration.Metadata;
        if (string.IsNullOrWhiteSpace(metadata.Id)
            || !ModuleIdPattern.IsMatch(metadata.Id))
        {
            throw new ArgumentException(
                $"Module id '{metadata.Id}' is invalid. Use lowercase kebab-case (for example 'my-module').",
                nameof(registration));
        }

        if (string.IsNullOrWhiteSpace(metadata.DisplayName))
            throw new ArgumentException($"Module '{metadata.Id}' must have a display name.", nameof(registration));
        if (string.IsNullOrWhiteSpace(metadata.Description))
            throw new ArgumentException($"Module '{metadata.Id}' must have a description.", nameof(registration));

        var source = metadata.Source;
        if (string.IsNullOrWhiteSpace(source.PluginName))
            throw new ArgumentException($"Module '{metadata.Id}' must name its source plugin.", nameof(registration));
        if (string.IsNullOrWhiteSpace(source.OriginalAuthor))
            throw new ArgumentException($"Module '{metadata.Id}' must name the source author.", nameof(registration));
        if (string.IsNullOrWhiteSpace(source.ReviewedVersion))
            throw new ArgumentException($"Module '{metadata.Id}' must name the reviewed source version.", nameof(registration));

        if (source.RepositoryUrl is null)
        {
            if (!source.IsFirstParty)
            {
                throw new ArgumentException(
                    $"Imported module '{metadata.Id}' must provide an upstream repository URL.",
                    nameof(registration));
            }
        }
        else if (!source.RepositoryUrl.IsAbsoluteUri
                 || !string.Equals(source.RepositoryUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Module '{metadata.Id}' must use an absolute HTTPS repository URL.",
                nameof(registration));
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        for (var i = _modules.Count - 1; i >= 0; i--)
            Deactivate(_modules[i]);

        _modules.Clear();
        _modulesById.Clear();
    }
}
#pragma warning restore CA1031

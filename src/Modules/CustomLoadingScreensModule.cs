// Source of this module:
// - Module id: custom-loading-screens
// - Feature name: Custom Loading Screens
// - Plugin: CustomLoadingScreens
// - Original author: Abyeon
// - Repository: https://github.com/Abyeon/CustomLoadingScreens
// - Reviewed version: 0.0.0.5
// - Reviewed commit: a54e6bc5993f61ab9d13511709cf1e2bca9d4048
// - Upstream files: LoadingScreenManager.cs, Configuration.cs, ConflictManager.cs, Plugin.cs, Windows/ConfigWindow.cs; FancyLoadingScreens handling adapted from VanillaPlus (commit 21debe4769627827f7fd4a85a8f800a321af461b, Features/FancyLoadingScreens/FancyLoadingScreens.cs)
// - Adaptation: Instance-owned port of Custom Loading Screens 0.0.0.5 with an isolated image list, inline vault settings, an /azu loadingscreens command instead of /customloadingscreens, VanillaPlus-style trigger-driven presentation with generation-checked asynchronous texture loading, and conflict suspension for the original plugin, Fancy Loading Screens and VanillaPlus' FancyLoadingScreens feature.
using AzusSecretVault.Core;
using AzusSecretVault.LoadingScreens;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.Modules;

/// <summary>Custom Loading Screens hosted as an isolated vault module.</summary>
public sealed class CustomLoadingScreensModule : IVaultModule, IModuleCommandHandler
{
    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu loadingscreens", "Open the Custom Loading Screens settings in the vault."),
        new("/azu loadingscreens help", "Show the Custom Loading Screens command help."),
    ];

    private readonly LoadingScreensSettings _settings = new();
    private ModuleContext? _context;
    private LoadingScreensUi? _ui;
    private LoadingScreenManager? _manager;
    private string? _settingsImportError;
    private string? _startupError;
    private LoadingScreenConflict _conflict;
    private long _nextConflictCheck;
    private bool _disposed;

    public CustomLoadingScreensModule(ModuleMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Metadata = metadata;
    }

    public ModuleMetadata Metadata { get; }

    public void Initialize(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _context = context;

        var (loadedSettings, importedOriginalSettings, settingsImportError) =
            LoadingScreensSettingsImporter.LoadOrImport(context);
        _settingsImportError = settingsImportError;
        CopySettings(loadedSettings, _settings);
        if (importedOriginalSettings)
        {
            context.PluginLog.Information(
                "The original Custom Loading Screens image list was imported into the vault's module. " +
                "This one-time import will not run again.");
        }

        _ui = new LoadingScreensUi(context, _settings);
        RefreshConflictState(force: true);

        context.SubscribeFrameworkUpdate(OnFrameworkUpdate);
        context.SubscribeActivePluginsChanged(OnActivePluginsChanged);
    }

    public void DrawSettings()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var errorColor = new Vector4(1f, 0.35f, 0.35f, 1f);

        if (_conflict != LoadingScreenConflict.None)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, errorColor))
            {
                ImGui.TextUnformatted(DescribeConflict(_conflict));
                ImGui.TextWrapped(DescribeConflictResolution(_conflict));
            }

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }
        else if (!string.IsNullOrWhiteSpace(_startupError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, errorColor))
                ImGui.TextWrapped($"Custom Loading Screens: {_startupError}");
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        if (!string.IsNullOrWhiteSpace(_settingsImportError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, errorColor))
                ImGui.TextWrapped($"Original Custom Loading Screens settings import: {_settingsImportError}");
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        _ui?.Draw();
    }

    public void ExecuteCommand(string arguments)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var command = arguments?.Trim().ToUpperInvariant() ?? string.Empty;
        switch (command)
        {
            case "HELP":
                Print("Custom Loading Screens commands:");
                Print("/azu loadingscreens - Open the Custom Loading Screens settings in the vault");
                Print("/azu loadingscreens help - Show this help");
                return;
            default:
                PrintError("Invalid usage: /azu loadingscreens [help]");
                return;
        }
    }

#pragma warning disable CA1065 // Cleanup failures must remain visible to ModuleManager.
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        var errors = new List<Exception>();

        if (_manager is not null)
        {
            var manager = _manager;
            _manager = null;
            TryCleanup(manager.Dispose, errors);
        }

        if (errors.Count > 0)
            throw new AggregateException("One or more Custom Loading Screens cleanup operations failed.", errors);
    }
#pragma warning restore CA1065

    private void OnFrameworkUpdate()
    {
        if (_disposed || _context is null)
            return;

        try
        {
            RefreshConflictState(force: false);

            if (_conflict != LoadingScreenConflict.None)
            {
                if (_manager is { IsStarted: true })
                    _manager.Stop();
                _manager?.Update();
                return;
            }

            if (!string.IsNullOrWhiteSpace(_startupError))
                return;

            if (!KamiToolKitHost.IsReady)
            {
                if (KamiToolKitHost.StartupError is { } error)
                {
                    _startupError = error;
                    _context.PluginLog.Error("Custom Loading Screens could not initialize its native UI library: {Error}", error);
                }

                return;
            }

            _manager ??= new LoadingScreenManager(_context, _settings);
            if (!_manager.IsStarted)
            {
                _manager.Start();
                _context.PluginLog.Information("Custom Loading Screens enabled its loading screen replacement.");
            }

            _manager.Update();
        }
#pragma warning disable CA1031 // A frame-level failure must remain isolated to this module.
        catch (Exception ex)
        {
            _startupError = $"The loading screen replacement could not run: {ex.Message}";
            _context.PluginLog.Error(ex, "Custom Loading Screens failed during its update cycle.");
            if (_manager is { IsStarted: true })
            {
                try
                {
                    _manager.Stop();
                }
#pragma warning disable CA1031 // Reporting the original frame failure takes priority.
                catch (Exception stopEx)
                {
                    _context.PluginLog.Error(stopEx, "Custom Loading Screens could not stop after a failure.");
                }
#pragma warning restore CA1031
            }
        }
#pragma warning restore CA1031
    }

    private void OnActivePluginsChanged()
    {
        if (_disposed)
            return;

        _nextConflictCheck = 0;
    }

    private void RefreshConflictState(bool force)
    {
        if (_context is null)
            return;

        var now = Stopwatch.GetTimestamp();
        if (!force && now < _nextConflictCheck)
            return;

        _nextConflictCheck = now + Stopwatch.Frequency;
        var conflict = DetectConflict();
        if (conflict == _conflict)
            return;

        var previous = _conflict;
        _conflict = conflict;

        if (conflict == LoadingScreenConflict.None)
        {
            if (previous != LoadingScreenConflict.None)
            {
                _context.PluginLog.Information(
                    "The loading-screen conflict is gone; the vault's Custom Loading Screens support resumed.");
            }

            return;
        }

        _context.PluginLog.Information($"Custom Loading Screens suspended: {DescribeConflict(conflict)}");
    }

    private LoadingScreenConflict DetectConflict()
    {
        if (_context is null)
            return LoadingScreenConflict.None;

        var loadedPlugins = _context.PluginInterface.InstalledPlugins
            .Where(plugin => plugin.IsLoaded)
            .Select(plugin => plugin.InternalName);
        return LoadingScreensConflictDetector.Detect(
            loadedPlugins,
            _context.PluginInterface.ConfigFile.DirectoryName);
    }

    private static string DescribeConflict(LoadingScreenConflict conflict)
        => conflict switch
        {
            LoadingScreenConflict.CustomLoadingScreens => "The original Custom Loading Screens plugin is active.",
            LoadingScreenConflict.FancyLoadingScreens => "Fancy Loading Screens (Dalamud.LoadingImage) is active.",
            LoadingScreenConflict.VanillaPlusFancyLoadingScreens =>
                "VanillaPlus' Fancy Loading Screens feature (FancyLoadingScreens) is enabled.",
            _ => "No loading-screen conflict is active.",
        };

    private static string DescribeConflictResolution(LoadingScreenConflict conflict)
        => conflict switch
        {
            LoadingScreenConflict.VanillaPlusFancyLoadingScreens =>
                "Custom Loading Screens is suspended because VanillaPlus attaches its own artwork to the same " +
                "loading screen. Disable the FancyLoadingScreens modification in VanillaPlus or unload VanillaPlus; " +
                "this module resumes automatically once no conflicting loading-screen replacement is active.",
            _ =>
                "Custom Loading Screens is suspended because another loading-screen replacement is active. " +
                "Disable or unload the conflicting plugin; this module resumes automatically once no conflicting " +
                "loading-screen replacement is active.",
        };

    private static void CopySettings(LoadingScreensSettings source, LoadingScreensSettings target)
    {
        target.ImagePaths = new List<string>(source.ImagePaths);
        target.Normalize();
    }

    private static bool TryCleanup(Action cleanup, List<Exception> errors)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        ArgumentNullException.ThrowIfNull(errors);

#pragma warning disable CA1031 // Every cleanup operation must run, even if an earlier one fails.
        try
        {
            cleanup();
            return true;
        }
        catch (Exception ex)
        {
            errors.Add(ex);
            return false;
        }
#pragma warning restore CA1031
    }

    private void Print(string message) => _context?.ChatGui.Print($"[{Plugin.DisplayName}] {message}");

    private void PrintError(string message) => _context?.ChatGui.PrintError($"[{Plugin.DisplayName}] {message}");
}

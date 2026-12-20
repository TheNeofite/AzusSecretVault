// Source of this module:
// - Module id: dropbox-trade
// - Feature name: Dropbox Trading
// - Plugin: Dropbox
// - Original author: kawaii
// - Repository: https://github.com/kawaii/Dropbox
// - Reviewed version: 1.0.0.6
// - Reviewed commit: 012f11da49d3e5b1f31599111e84631819a52940
// - Upstream files: Plugin.cs, Config.cs, Memory.cs, Utils.cs, ClickGeneric.cs, ItemDescriptor.cs, QueueEntry.cs, TradeQueueEntry.cs, Dropbox.cs, TaskAddItemsToTrade.cs, TradeTask.cs, ItemQueueUI.cs, TradeQueueUI.cs
// - Adaptation: Instance-owned port of Dropbox 1.0.0.6 with isolated module settings, an inline vault UI, an /azu dropbox command instead of /dropbox, its own frame task queue and throttlers instead of ECommons, and suspension instead of a second automation while the original Dropbox plugin is loaded.
using AzusSecretVault.Core;
using AzusSecretVault.Dropbox;
using AzusSecretVault.UI;
using Dalamud.Game.Chat;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.Modules;

/// <summary>Dropbox's item and gil trading helpers as an isolated vault module.</summary>
public sealed class DropboxModule : IVaultModule, IModuleCommandHandler
{
    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu dropbox", "Open the Dropbox settings in the vault."),
        new("/azu dropbox help", "Show the Dropbox command help."),
    ];

    private readonly DropboxSettings _settings = new();
    private ModuleContext? _context;
    private DropboxTradeController? _controller;
    private DropboxUi? _ui;
    private string? _settingsImportError;
    private long _nextConflictCheck;
    private bool _suspended;
    private bool _disposed;

    public DropboxModule(ModuleMetadata metadata)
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
            DropboxSettingsImporter.LoadOrImport(context);
        _settingsImportError = settingsImportError;
        CopySettings(loadedSettings, _settings);

        if (importedOriginalSettings)
        {
            context.PluginLog.Information(
                "The original Dropbox settings were imported into the vault's Dropbox module. " +
                "This one-time import will not run again.");
        }

        // The original resets the runtime switch on load unless it is meant to survive restarts.
        if (!_settings.PermanentActive && _settings.Active)
        {
            _settings.Active = false;
            _settings.SaveTo(context.Settings);
            context.SaveSettings();
        }

        var catalog = new DropboxItemCatalog(context);
        var memory = new DropboxMemory(context);
        _controller = new DropboxTradeController(context, _settings, memory, catalog);
        _ui = new DropboxUi(context, _settings, _controller);

        context.SubscribeFrameworkUpdate(OnFrameworkUpdate);
        context.ChatGui.ChatMessage += OnChatMessage;
        context.OnDispose(() => context.ChatGui.ChatMessage -= OnChatMessage);
        context.SubscribeActivePluginsChanged(OnActivePluginsChanged);
        RefreshConflictState(force: true);
    }

    public void DrawSettings()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!string.IsNullOrWhiteSpace(_settingsImportError))
        {
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
                ImGui.TextWrapped($"Original Dropbox settings import: {_settingsImportError}");
        }

        _ui?.Draw();
    }

    public void ExecuteCommand(string arguments)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var command = arguments?.Trim() ?? string.Empty;
        if (command.Length == 0)
        {
            VaultUi.ShowModule(Metadata.Id);
            return;
        }

        if (command.Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            Print("Dropbox commands:");
            Print("/azu dropbox - Open the Dropbox settings in the vault");
            Print("/azu dropbox help - Show this help");
            return;
        }

        PrintError("Invalid usage: /azu dropbox [help]");
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _controller?.StopTasks();
    }

    private void OnFrameworkUpdate()
    {
        if (_context is null || _controller is null)
            return;

        RefreshConflictState(force: false);

        try
        {
            _controller.Update();
        }
#pragma warning disable CA1031 // A frame-level failure must remain isolated to this module.
        catch (Exception ex)
        {
            _context.PluginLog.Error(ex, "The Dropbox module failed during its update cycle.");
        }
#pragma warning restore CA1031
    }

    private void OnChatMessage(IHandleableChatMessage message)
    {
        if (_controller is null)
            return;

        try
        {
            _controller.OnChatMessage(message);
        }
#pragma warning disable CA1031 // A chat message must never break the chat pipeline.
        catch (Exception ex)
        {
            _context?.PluginLog.Error(ex, "The Dropbox module failed while reading a chat message.");
        }
#pragma warning restore CA1031
    }

    private void OnActivePluginsChanged() => _nextConflictCheck = 0;

    private void RefreshConflictState(bool force)
    {
        if (_context is null || _controller is null)
            return;

        var now = Environment.TickCount64;
        if (!force && now < _nextConflictCheck)
            return;

        _nextConflictCheck = now + 1000;
        var conflict = IsOriginalDropboxLoaded(_context);
        if (conflict == _suspended)
            return;

        _suspended = conflict;
        _controller.IsSuspended = conflict;
        if (conflict)
        {
            _context.PluginLog.Warning(
                "The original Dropbox plugin is active. The vault's Dropbox automation is paused.");
        }
        else
        {
            _context.PluginLog.Information(
                "The original Dropbox plugin is no longer active. The vault's Dropbox automation resumes.");
        }
    }

    private static bool IsOriginalDropboxLoaded(ModuleContext context)
        => context.PluginInterface.InstalledPlugins.Any(plugin =>
            plugin.IsLoaded && string.Equals(plugin.InternalName, "Dropbox", StringComparison.Ordinal));

    private static void CopySettings(DropboxSettings source, DropboxSettings target)
    {
        target.Delay = source.Delay;
        target.NoOp = source.NoOp;
        target.AutoConfirm5 = source.AutoConfirm5;
        target.AutoConfirmGil = source.AutoConfirmGil;
        target.Silent = source.Silent;
        target.PermanentActive = source.PermanentActive;
        target.Active = source.Active;
        target.TradeQueue = source.TradeQueue;
    }

    private void Print(string message) => _context?.ChatGui.Print($"[{Plugin.DisplayName}] {message}");

    private void PrintError(string message) => _context?.ChatGui.PrintError($"[{Plugin.DisplayName}] {message}");
}

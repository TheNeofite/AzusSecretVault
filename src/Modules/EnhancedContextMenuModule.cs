// Source of this module:
// - Module id: enhanced-context-menu
// - Feature name: Enhanced Context Menu
// - Plugin: Enhanced Context Menu
// - Original author: exatrines
// - Repository: this source tree (privately maintained, no upstream tracking)
// - Reviewed version: 1.1.2.0
// - Reviewed commit: local-snapshot-2026-12-16
// - Upstream files: Plugin.cs, Configuration.cs, Context/ContextCapture.cs, Context/MenuEntryKey.cs, Context/MenuSession.cs, Context/MenuTargetWatch.cs, Context/NativeContextMenu.cs, UI/ActionsPanel.cs, UI/ConfigWindow.cs
// - Adaptation: Privately maintained Vault module. The context-menu capture, overlay panel and settings were adapted to the Vault's ImGui UI and ModuleContext lifecycle; gamepad input routing and the OmenTools bridge are intentionally omitted.
using AzusSecretVault.Core;
using AzusSecretVault.EnhancedContextMenu;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.Modules;

/// <summary>Moves plugin context menu entries into an overlay panel beside the game menu.</summary>
public sealed class EnhancedContextMenuModule : IVaultModule, IModuleCommandHandler
{
    private const string OriginalPluginInternalName = "EnhancedContextMenu";

    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu contextmenu", "Open the Enhanced Context Menu settings in the vault."),
        new("/azu contextmenu help", "Show the Enhanced Context Menu command help."),
    ];

    private readonly object _sessionGate = new();
    private ModuleContext? _context;
    private EnhancedContextMenuSettings? _settings;
    private ContextMenuCapture? _capture;
    private ContextMenuPanel? _panel;
    private MenuSession? _session;
    private string? _captureError;
    private string? _settingsImportError;
    private string? _saveError;
    private string _entryFilter = string.Empty;
    private int _entryFilterMode;
    private bool _faulted;
    private bool _executing;
    private int _openWaitFrames;
    private bool _suspended;
    private long _nextConflictCheck;
    private bool _disposed;

    public EnhancedContextMenuModule(ModuleMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Metadata = metadata;
    }

    public ModuleMetadata Metadata { get; }

    internal bool ShouldCapture =>
        _capture != null && !_faulted && !_suspended && _settings is { Active: true };

    public void Initialize(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _context = context;
        var (settings, _, settingsImportError) = EnhancedContextMenuSettingsImporter.LoadOrImport(context);
        _settingsImportError = settingsImportError;
        _settings = settings;
        _settings.SaveTo(context.Settings);
        _panel = new ContextMenuPanel(this, _settings);

        try
        {
            _capture = new ContextMenuCapture(this, context, _settings);
        }
#pragma warning disable CA1031 // A missing Dalamud internal must leave the rest of the vault usable.
        catch (Exception ex)
        {
            _captureError = ex.Message;
            context.PluginLog.Error(ex, "Enhanced Context Menu capture is unavailable in this Dalamud build.");
        }
#pragma warning restore CA1031

        context.SubscribeFrameworkUpdate(OnFrameworkUpdate);
        context.SubscribeUiDraw(OnUiDraw);
        context.SubscribeAddonEvent(AddonEvent.PreFinalize, "ContextMenu", OnMenuGone);
        context.SubscribeActivePluginsChanged(OnPluginsChanged);
        context.PluginInterface.UiBuilder.HideUi += OnUiHidden;
        context.OnDispose(() => context.PluginInterface.UiBuilder.HideUi -= OnUiHidden);
        RefreshConflictState(force: true);
    }

    public void DrawSettings()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_settings is null)
            return;

        if (_suspended)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
            {
                ImGui.TextWrapped(
                    "The original Enhanced Context Menu plugin is active. This module pauses its capture " +
                    "until the original plugin is unloaded.");
            }

            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        if (!string.IsNullOrWhiteSpace(_captureError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
                ImGui.TextWrapped($"Context menu capture: {_captureError}");
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        if (!string.IsNullOrWhiteSpace(_settingsImportError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
                ImGui.TextWrapped($"Original Enhanced Context Menu settings import: {_settingsImportError}");
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        if (!string.IsNullOrWhiteSpace(_saveError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
                ImGui.TextWrapped(_saveError);
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        DrawGeneralSettings();
        DrawAppearanceSettings();
        DrawEntrySettings();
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
            Print("Enhanced Context Menu commands:");
            Print("/azu contextmenu - Open the settings in the vault");
            Print("/azu contextmenu help - Show this help");
            return;
        }

        PrintError("Invalid usage: /azu contextmenu [help]");
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        CloseSession();
        _capture?.Dispose();
        _capture = null;
    }

    internal void BeginSession(IMenuOpenedArgs args, IMenuItem[] items, MenuTargetWatch watch)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(watch);
        if (_context is null)
            return;

        var session = new MenuSession(args, watch)
        {
            LoadedPlugins = _context.PluginInterface.InstalledPlugins
                .Where(plugin => plugin.IsLoaded)
                .ToArray(),
        };
        session.Push(Metadata.DisplayName, items);
        lock (_sessionGate)
        {
            _session = session;
            _openWaitFrames = 0;
        }
    }

    internal void CloseSession()
    {
        lock (_sessionGate)
            _session = null;
    }

    internal void Fail(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (_faulted)
            return;

        _faulted = true;
        _context?.PluginLog.Error(exception, "Context menu capture stopped.");
        CloseSession();
    }

    internal bool TryCopyLevel(out PanelLevel level)
    {
        lock (_sessionGate)
        {
            if (_session == null)
            {
                level = default;
                return false;
            }

            var current = _session.Current;
            level = new PanelLevel(current.Title, current.Items, _session.Depth > 1, false, current.Selected);
            return true;
        }
    }

    internal void Back()
    {
        lock (_sessionGate)
            _session?.Pop();
    }

    internal void Execute(int index)
    {
        if (_executing)
            return;

        IMenuItem? item = null;
        IMenuArgs? source = null;
        var expired = false;
        lock (_sessionGate)
        {
            if (_session == null || index < 0 || index >= _session.Current.Items.Length)
                return;

            if (!SessionAlive(_session))
            {
                expired = true;
            }
            else
            {
                item = _session.Current.Items[index];
                source = _session.Args;
            }
        }

        if (expired)
        {
            CloseSession();
            return;
        }

        if (item == null || source == null)
            return;

        if (item.OnClicked is not { } clicked || !item.IsEnabled)
            return;

        _executing = true;
        var opened = false;
        var args = new ClickArgs(source, item.Name ?? new SeString(), (name, children) =>
        {
            opened = OpenSubmenu(item, name, children);
        });

        try
        {
            clicked(args);
        }
#pragma warning disable CA1031 // A failing entry callback must not break the vault UI.
        catch (Exception ex)
        {
            _context?.PluginLog.Error(ex, "Context menu entry failed.");
            opened = false;
        }
#pragma warning restore CA1031
        finally
        {
            args.Active = false;
            _executing = false;
        }

        if (!opened)
        {
            NativeContextMenu.Close();
            CloseSession();
        }
    }

    private bool OpenSubmenu(IMenuItem parent, SeString? name, IReadOnlyList<IMenuItem> children)
    {
        if (_capture == null || children.Count == 0)
            return false;

        ContextMenuType type;
        lock (_sessionGate)
        {
            if (_session == null)
                return false;

            if (_session.Depth >= MenuSession.MaxDepth)
                return true;

            type = _session.Args.MenuType;
        }

        var visible = _settings!.SelectVisible(type, children);
        if (visible.Length == 0)
            return true;

        var title = string.IsNullOrWhiteSpace(name?.TextValue) ? "Plugin actions" : name!.TextValue;
        if (!_capture.CanMoveAll(visible))
        {
            _context?.PluginLog.Information("The last submenu was returned to the game menu.");
            var label = string.IsNullOrWhiteSpace(name?.TextValue)
                ? new SeStringBuilder().Append(title).Build()
                : name!;
            _capture.ReturnToGame(label, visible, parent);
            return true;
        }

        lock (_sessionGate)
        {
            if (_session == null)
                return false;

            _session.Push(title, visible);
            return true;
        }
    }

    private static bool SessionAlive(MenuSession session) =>
        NativeContextMenu.GameIsForeground()
        && session.StillValid()
        && session.PluginsStillLoaded();

    private void OnFrameworkUpdate()
    {
        if (_settings is { Dirty: true } settings && _context is not null)
        {
            settings.SaveTo(_context.Settings);
            if (_context.SaveSettings())
                settings.MarkSaved();
            else
                _saveError = "The context menu settings could not be saved. See the Dalamud log for details.";
        }

        RefreshConflictState(force: false);

        MenuSession? session;
        lock (_sessionGate)
            session = _session;

        if (session == null)
            return;

        if (!SessionAlive(session))
        {
            CloseSession();
            return;
        }

        var open = NativeContextMenu.IsOpen();
        var drop = false;
        lock (_sessionGate)
        {
            if (_session == null)
                return;

            if (open)
            {
                _openWaitFrames = -1;
                return;
            }

            if (_openWaitFrames < 0 || ++_openWaitFrames > 5)
                drop = true;
        }

        if (drop)
            CloseSession();
    }

    private void OnUiDraw()
    {
        try
        {
            _panel?.Draw();
        }
#pragma warning disable CA1031 // Overlay drawing must never escape into Dalamud's UI draw callbacks.
        catch (Exception ex)
        {
            _context?.PluginLog.Error(ex, "Enhanced Context Menu could not draw its overlay panel.");
        }
#pragma warning restore CA1031
    }

    private void OnMenuGone(AddonEvent type, Dalamud.Game.Addon.Lifecycle.AddonArgTypes.AddonArgs args)
        => CloseSession();

    private void OnUiHidden() => CloseSession();

    private void OnPluginsChanged()
    {
        CloseSession();
        _nextConflictCheck = 0;
    }

    private void RefreshConflictState(bool force)
    {
        if (_context is null)
            return;

        var now = Environment.TickCount64;
        if (!force && now < _nextConflictCheck)
            return;

        _nextConflictCheck = now + 1000;
        var conflict = _context.PluginInterface.InstalledPlugins.Any(plugin =>
            plugin.IsLoaded
            && string.Equals(plugin.InternalName, OriginalPluginInternalName, StringComparison.Ordinal));
        if (conflict == _suspended)
            return;

        _suspended = conflict;
        if (conflict)
        {
            CloseSession();
            _context.PluginLog.Warning(
                "The original Enhanced Context Menu plugin is active. The vault's context menu overlay is paused.");
        }
        else
        {
            _context.PluginLog.Information(
                "The original Enhanced Context Menu plugin is no longer active. The vault's overlay resumes.");
        }
    }

    private void DrawGeneralSettings()
    {
        Widgets.SectionHeader(FontAwesomeIcon.MousePointer, "Overlay");

        using (Widgets.BeginSettingsTable("##contextMenuGeneralTable", 260f))
        {
            var active = _settings!.Active;
            if (Widgets.ToggleRow("Enable overlay", "Move plugin context menu entries into the side panel.", ref active))
            {
                _settings.Active = active;
                if (!active)
                    CloseSession();
                SaveSettings();
            }

            var showHeader = _settings.ShowHeader;
            if (Widgets.ToggleRow("Show header", "Draw the menu title above the entries.", ref showHeader))
            {
                _settings.ShowHeader = showHeader;
                SaveSettings();
            }

            Widgets.Row("Direction", "Side of the native menu the panel opens toward.", () =>
            {
                var direction = _settings.Direction;
                if (!ImGui.BeginCombo("##contextMenuDirection", direction.ToString()))
                    return;

                try
                {
                    foreach (var value in Enum.GetValues<ContextMenuPanelDirection>())
                    {
                        if (ImGui.Selectable(value.ToString(), value == direction))
                        {
                            _settings.Direction = value;
                            SaveSettings();
                        }
                    }
                }
                finally
                {
                    ImGui.EndCombo();
                }
            });

            Widgets.Row("Offset X", "Horizontal offset of the panel in pixels.", () =>
            {
                var x = _settings.OffsetX;
                if (ImGui.SliderInt("##contextMenuOffsetX", ref x, -400, 400))
                {
                    _settings.OffsetX = x;
                    SaveSettings();
                }
            });

            Widgets.Row("Offset Y", "Vertical offset of the panel in pixels.", () =>
            {
                var y = _settings.OffsetY;
                if (ImGui.SliderInt("##contextMenuOffsetY", ref y, -400, 400))
                {
                    _settings.OffsetY = y;
                    SaveSettings();
                }
            });

            Widgets.Row("Font size", "Base font size of the overlay in pixels.", () =>
            {
                var size = _settings.FontSizePx;
                if (ImGui.SliderInt("##contextMenuFontSize", ref size, 12, 32))
                {
                    _settings.FontSizePx = size;
                    SaveSettings();
                }
            });

            Widgets.Row("Font scale", "Additional text scale of the overlay in percent.", () =>
            {
                var scale = _settings.FontScalePercent;
                if (ImGui.SliderInt("##contextMenuFontScale", ref scale, 100, 300))
                {
                    _settings.FontScalePercent = scale;
                    SaveSettings();
                }
            });
        }
    }

    private void DrawAppearanceSettings()
    {
        Widgets.SectionHeader(FontAwesomeIcon.Palette, "Colors");

        using (Widgets.BeginSettingsTable("##contextMenuColorTable", 260f))
        {
            ColorRow("Background", "cmBackground", _settings!.Background,
                EnhancedContextMenuSettings.DefaultBackground, value => _settings.Background = value);
            ColorRow("Background (active)", "cmBackgroundActive", _settings.BackgroundActive,
                EnhancedContextMenuSettings.DefaultBackgroundActive, value => _settings.BackgroundActive = value);
            ColorRow("Text", "cmText", _settings.Text,
                EnhancedContextMenuSettings.DefaultText, value => _settings.Text = value);
            ColorRow("Text (active)", "cmTextActive", _settings.TextActive,
                EnhancedContextMenuSettings.DefaultTextActive, value => _settings.TextActive = value);
            ColorRow("Header text", "cmHeaderText", _settings.HeaderText,
                EnhancedContextMenuSettings.DefaultHeaderText, value => _settings.HeaderText = value);
            ColorRow("Border", "cmBorder", _settings.Border,
                EnhancedContextMenuSettings.DefaultBorder, value => _settings.Border = value);

            var overrideText = _settings.OverridePluginTextColor;
            if (Widgets.ToggleRow("Override text colors",
                    "Ignore text colors set by the plugin that added an entry.", ref overrideText))
            {
                _settings.OverridePluginTextColor = overrideText;
                SaveSettings();
            }

            Widgets.Row("Reset colors", null, () =>
            {
                if (ImGui.Button("Reset##contextMenuResetColors"))
                {
                    _settings.Background = EnhancedContextMenuSettings.DefaultBackground;
                    _settings.BackgroundActive = EnhancedContextMenuSettings.DefaultBackgroundActive;
                    _settings.Text = EnhancedContextMenuSettings.DefaultText;
                    _settings.TextActive = EnhancedContextMenuSettings.DefaultTextActive;
                    _settings.HeaderText = EnhancedContextMenuSettings.DefaultHeaderText;
                    _settings.Border = EnhancedContextMenuSettings.DefaultBorder;
                    SaveSettings();
                }
            });
        }
    }

    private void DrawEntrySettings()
    {
        Widgets.SectionHeader(FontAwesomeIcon.ListUl, "Entries");

        ImGui.TextWrapped("Entries are discovered automatically when you open a context menu.");
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
            ImGui.TextWrapped("Hidden entries stay on the native menu instead of the overlay.");

        ImGui.SetNextItemWidth(Theme.Px(200f));
        ImGui.InputTextWithHint("##contextMenuEntryFilter", "Search", ref _entryFilter, 100);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Theme.Px(140f));
        if (ImGui.BeginCombo("##contextMenuEntryFilterMode", EntryFilterLabel(_entryFilterMode)))
        {
            try
            {
                for (var i = 0; i < 3; i++)
                {
                    if (ImGui.Selectable(EntryFilterLabel(i), _entryFilterMode == i))
                        _entryFilterMode = i;
                }
            }
            finally
            {
                ImGui.EndCombo();
            }
        }

        var entries = _settings!.Snapshot();
        ImGui.BeginChild("###contextMenuEntryList", new Vector2(0, Theme.Px(220f)), true);
        try
        {
            if (entries.Length == 0)
            {
                ImGui.TextDisabled("No entries yet. Open a context menu once to discover them.");
                return;
            }

            var filter = _entryFilter.Trim();
            var shown = entries.Where(entry => Matches(entry, filter)).ToArray();
            if (shown.Length == 0)
            {
                ImGui.TextDisabled("No matches.");
                return;
            }

            var index = 0;
            foreach (var group in shown
                .GroupBy(entry => string.IsNullOrWhiteSpace(entry.Source) ? "Unknown" : entry.Source)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
            {
                ImGui.TextColored(Theme.Accent, group.Key);
                foreach (var entry in group.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var visible = !entry.Hidden;
                    if (ImGui.Checkbox($"{Caption(entry)}##contextMenuEntry{index}", ref visible))
                    {
                        _settings.SetShown(entry, visible);
                        SaveSettings();
                    }

                    index++;
                }
            }
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    private void ColorRow(
        string label,
        string id,
        Vector4 current,
        Vector4 fallback,
        Action<Vector4> apply)
    {
        Widgets.Row(label, null, () =>
        {
            ImGui.SetNextItemWidth(Theme.Px(150f));
            var color = current;
            if (ImGui.ColorEdit4($"##{id}", ref color, ImGuiColorEditFlags.NoInputs))
            {
                apply(color);
                SaveSettings();
            }

            ImGui.SameLine();
            if (ImGui.Button($"Reset##{id}"))
            {
                apply(fallback);
                SaveSettings();
            }
        });
    }

    private bool Matches(ContextMenuEntryRecord entry, string filter)
    {
        if (_entryFilterMode == 1 && entry.Hidden)
            return false;
        if (_entryFilterMode == 2 && !entry.Hidden)
            return false;
        if (filter.Length == 0)
            return true;

        return entry.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || entry.Source.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private static string Caption(ContextMenuEntryRecord entry)
    {
        var label = entry.Name.Replace("#", "", StringComparison.Ordinal).Trim();
        if (label.Length == 0)
            label = "(unnamed)";
        if (label.Length > 80)
            label = label[..80];
        return label;
    }

    private static string EntryFilterLabel(int mode) => mode switch
    {
        1 => "Enabled only",
        2 => "Disabled only",
        _ => "All",
    };

    private void SaveSettings()
    {
        if (_settings is null || _context is null)
            return;

        _settings.SaveTo(_context.Settings);
        if (_context.SaveSettings())
        {
            _settings.MarkSaved();
            _saveError = null;
        }
        else
        {
            _saveError = "The context menu settings could not be saved. See the Dalamud log for details.";
        }
    }

    private void Print(string message) => _context?.ChatGui.Print($"[{Plugin.DisplayName}] {message}");

    private void PrintError(string message) => _context?.ChatGui.PrintError($"[{Plugin.DisplayName}] {message}");
}

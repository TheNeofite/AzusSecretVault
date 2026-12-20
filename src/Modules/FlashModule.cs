// Source of this module:
// - Module id: flash
// - Feature name: Flash
// - Plugin: Flash
// - Original author: MrReeh
// - Repository: https://github.com/mr-reeh/flash
// - Reviewed version: 0.4.0.0
// - Reviewed commit: 9277a246a938e520d610d2a7fed41e813388ac1d
// - Upstream files: Plugin.cs, Configuration.cs, PluginUi.cs, GlamourerIpc.cs, ActionHook.cs, EmoteHook.cs, EmoteWatcher.cs, NativeCharacterHelper.cs, NativeInventoryHelper.cs, DebugLogUi.cs
// - Adaptation: Vault module. Detection, pending strips and gear restoration are instance-owned; settings and controls live in the Vault module card, the debug log is a Vault floating window, and the standalone /flash command is replaced by /azu flash. The unused native inventory helper is omitted because gear is restored from the captured Glamourer state.
using AzusSecretVault.Core;
using AzusSecretVault.Flash;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Glamourer.Api.Enums;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace AzusSecretVault.Modules;

/// <summary>Flash's emote/action driven gear changes through Glamourer as a vault module.</summary>
public sealed class FlashModule : IVaultModule, IModuleCommandHandler
{
    private const string OriginalPluginInternalName = "Flash";

    internal static IReadOnlyList<ModuleCommandHelp> CommandHelp { get; } =
    [
        new("/azu flash", "Open the Flash settings in the vault."),
        new("/azu flash log", "Show or hide the Flash debug log window."),
        new("/azu flash dumpstate", "Write the decoded Glamourer state to the Dalamud log."),
        new("/azu flash help", "Show the Flash command help."),
    ];

    private ModuleContext? _context;
    private FlashSettings? _settings;
    private FlashGlamourer? _glamourer;
    private FlashDebugLog? _debugLog;
    private FlashController? _controller;
    private bool _debugWindowOpen;
    private bool _suspended;
    private long _nextConflictCheck;
    private bool _disposed;

    private FlashTriggerType _newTriggerType = FlashTriggerType.Emote;
    private string _newEmoteSearch = string.Empty;
    private int _newEmoteIdOverride;
    private string _newActionSearch = string.Empty;
    private int _newActionIdOverride;

    public FlashModule(ModuleMetadata metadata)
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
        var (settings, _, _) = FlashSettingsImporter.LoadOrImport(context);
        _settings = settings;
        // The module's own switch is the single master control. The original plugin's
        // separate enable flag stays true so an old imported "disabled" value cannot make
        // the module look active while doing nothing.
        _settings.PluginEnabled = true;
        _settings.SaveTo(context.Settings);

        _debugLog = new FlashDebugLog();
        _glamourer = new FlashGlamourer(context.PluginInterface, context.PluginLog);
        _glamourer.ResolveEmperorsSetItemIds(context.DataManager);
        _controller = new FlashController(context, _settings, _glamourer, _debugLog);

        context.SubscribeFrameworkUpdate(OnFrameworkUpdate);
        context.SubscribeUiDraw(DrawDebugWindow);
        RefreshConflictState(force: true);
    }

    public void DrawSettings()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_settings is null || _glamourer is null || _controller is null || _debugLog is null || _context is null)
            return;

        if (_suspended)
        {
            ImGui.TextColored(
                new Vector4(1f, 0.35f, 0.35f, 1f),
                "The original Flash plugin is active. This module pauses its gear changes until the original is unloaded.");
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        var glamourerReady = _glamourer.IsAvailable();
        ImGui.TextColored(
            glamourerReady ? new Vector4(0.4f, 1f, 0.4f, 1f) : new Vector4(1f, 0.4f, 0.4f, 1f),
            glamourerReady
                ? "Glamourer: connected"
                : "Glamourer: not detected - install and load Glamourer to change gear.");

        DrawGearMode();
        DrawSlots();
        DrawAddMapping();
        DrawEntryTable();

        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        if (ImGui.Button(_debugWindowOpen ? "Hide debug log##flashDebug" : "Show debug log##flashDebug"))
            _debugWindowOpen = !_debugWindowOpen;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("A log of every emote/action you use with its exact id and name, for confirming detection and finding ids.");
    }

    public void ExecuteCommand(string arguments)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_settings is null)
            return;

        var command = arguments?.Trim().ToUpperInvariant() ?? string.Empty;
        switch (command)
        {
            case "":
                VaultUi.ShowModule(Metadata.Id);
                return;
            case "LOG":
                _debugWindowOpen = !_debugWindowOpen;
                Print($"Debug log {(_debugWindowOpen ? "shown" : "hidden")}.");
                return;
            case "DUMPSTATE":
                _controller?.DumpLocalPlayerState();
                return;
            case "HELP":
                Print("Flash commands:");
                Print("/azu flash - Open the settings in the vault");
                Print("/azu flash log - Show or hide the debug log window");
                Print("/azu flash dumpstate - Write the decoded Glamourer state to the Dalamud log");
                return;
            default:
                PrintError("Invalid usage: /azu flash [log|dumpstate|help]");
                return;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _controller?.Dispose();
        _controller = null;
    }

    private void OnFrameworkUpdate()
    {
        RefreshConflictState(force: false);
        _controller?.Update();
    }

    private void RefreshConflictState(bool force)
    {
        if (_context is null || _controller is null)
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
            _controller.Suspend();
            _context.PluginLog.Warning(
                "The original Flash plugin is active. The vault's gear changes are paused.");
        }
        else
        {
            _controller.Resume();
            _context.PluginLog.Information(
                "The original Flash plugin is no longer active. The vault's gear changes resume.");
        }
    }

    private void DrawGearMode()
    {
        Widgets.SectionHeader(FontAwesomeIcon.User, "Gear mode");
        using (Widgets.BeginSettingsTable("##flashGearModeTable", 260f))
        {
            Widgets.Row("While changed", "Gear worn while a mapped trigger is active.", () =>
            {
                var isSmallclothes = _settings!.StripMode == FlashStripMode.Smallclothes;
                if (ImGui.RadioButton("Smallclothes", isSmallclothes))
                {
                    _settings.StripMode = FlashStripMode.Smallclothes;
                    SaveSettings();
                }

                ImGui.SameLine();
                if (ImGui.RadioButton("Emperor's Set", !isSmallclothes))
                {
                    _settings.StripMode = FlashStripMode.EmperorsSet;
                    SaveSettings();
                }
            }, 220f);
        }
    }

    private void DrawSlots()
    {
        Widgets.SectionHeader(FontAwesomeIcon.Tshirt, "Slots to change");
        if (ImGui.BeginTable("##flashSlots", 5))
        {
            foreach (var slot in FlashSettings.StrippableSlots)
            {
                ImGui.TableNextColumn();
                var enabled = _settings!.EnabledSlots.Contains(slot);
                if (ImGui.Checkbox(FlashSettings.SlotDisplayNames[slot], ref enabled))
                {
                    if (enabled)
                        _settings.EnabledSlots.Add(slot);
                    else
                        _settings.EnabledSlots.Remove(slot);

                    SaveSettings();
                }
            }

            ImGui.EndTable();
        }
    }

    private void DrawAddMapping()
    {
        Widgets.SectionHeader(FontAwesomeIcon.ListUl, "Mappings");

        if (ImGui.RadioButton("Emote##flashTriggerType", _newTriggerType == FlashTriggerType.Emote))
            _newTriggerType = FlashTriggerType.Emote;
        ImGui.SameLine();
        if (ImGui.RadioButton("Action##flashTriggerType", _newTriggerType == FlashTriggerType.Action))
            _newTriggerType = FlashTriggerType.Action;

        if (_newTriggerType == FlashTriggerType.Emote)
            DrawAddEmoteRow();
        else
            DrawAddActionRow();
    }

    private void DrawAddEmoteRow()
    {
        ImGui.InputTextWithHint("##flashEmoteSearch", "Emote name (e.g. Dance, Salute)", ref _newEmoteSearch, 64);

        var sheet = _context?.DataManager.GetExcelSheet<Emote>();
        Emote? matched = null;
        if (!string.IsNullOrWhiteSpace(_newEmoteSearch) && sheet is not null)
        {
            foreach (var row in sheet)
            {
                var name = row.Name.ExtractText();
                if (!string.IsNullOrEmpty(name)
                    && name.Contains(_newEmoteSearch, StringComparison.OrdinalIgnoreCase))
                {
                    matched = row;
                    break;
                }
            }
        }

        DrawMatchPreview(matched?.Name.ExtractText(), matched?.RowId, "Emote", _newEmoteSearch);

        ImGui.SetNextItemWidth(Theme.Px(120f));
        ImGui.InputInt("Emote ID override (optional)", ref _newEmoteIdOverride);
        if (_newEmoteIdOverride > 0 && sheet is not null)
        {
            var overrideName = sheet.GetRowOrDefault((uint)_newEmoteIdOverride)?.Name.ExtractText();
            ImGui.TextColored(
                new Vector4(0.7f, 0.9f, 1f, 1f),
                string.IsNullOrEmpty(overrideName)
                    ? $"Will use: (unknown, id {_newEmoteIdOverride})"
                    : $"Will use: {overrideName} (id {_newEmoteIdOverride})");
        }

        var hasOverride = _newEmoteIdOverride > 0;
        ImGui.BeginDisabled(matched is null && !hasOverride);
        if (ImGui.Button("Add mapping##flashAddEmote"))
        {
            uint emoteId;
            string emoteName;

            if (hasOverride)
            {
                emoteId = (uint)_newEmoteIdOverride;
                var overrideName = sheet?.GetRowOrDefault(emoteId)?.Name.ExtractText();
                emoteName = string.IsNullOrEmpty(overrideName) ? $"Emote {emoteId}" : overrideName;
            }
            else
            {
                emoteId = matched!.Value.RowId;
                emoteName = matched.Value.Name.ExtractText();
            }

            _settings!.Entries.Add(new FlashEntry
            {
                TriggerType = FlashTriggerType.Emote,
                EmoteId = emoteId,
                EmoteName = emoteName,
            });
            SaveSettings();

            _newEmoteSearch = string.Empty;
            _newEmoteIdOverride = 0;
        }

        ImGui.EndDisabled();
    }

    private void DrawAddActionRow()
    {
        ImGui.InputTextWithHint("##flashActionSearch", "Action name (e.g. Provoke)", ref _newActionSearch, 64);

        var sheet = _context?.DataManager.GetExcelSheet<LuminaAction>();
        LuminaAction? matched = null;
        if (!string.IsNullOrWhiteSpace(_newActionSearch) && sheet is not null)
        {
            foreach (var row in sheet)
            {
                var name = row.Name.ExtractText();
                if (!string.IsNullOrEmpty(name)
                    && name.Contains(_newActionSearch, StringComparison.OrdinalIgnoreCase))
                {
                    matched = row;
                    break;
                }
            }
        }

        DrawMatchPreview(matched?.Name.ExtractText(), matched?.RowId, "Action", _newActionSearch);

        ImGui.SetNextItemWidth(Theme.Px(120f));
        ImGui.InputInt("Action ID override (optional)", ref _newActionIdOverride);
        if (_newActionIdOverride > 0 && sheet is not null)
        {
            var overrideName = sheet.GetRowOrDefault((uint)_newActionIdOverride)?.Name.ExtractText();
            ImGui.TextColored(
                new Vector4(0.7f, 0.9f, 1f, 1f),
                string.IsNullOrEmpty(overrideName)
                    ? $"Will use: (unknown, id {_newActionIdOverride})"
                    : $"Will use: {overrideName} (id {_newActionIdOverride})");
        }

        using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
            ImGui.TextWrapped("Action mappings always use a duration, because there is no animation end to detect.");

        var hasOverride = _newActionIdOverride > 0;
        ImGui.BeginDisabled(matched is null && !hasOverride);
        if (ImGui.Button("Add mapping##flashAddAction"))
        {
            uint actionId;
            string actionName;

            if (hasOverride)
            {
                actionId = (uint)_newActionIdOverride;
                var overrideName = sheet?.GetRowOrDefault(actionId)?.Name.ExtractText();
                actionName = string.IsNullOrEmpty(overrideName) ? $"Action {actionId}" : overrideName;
            }
            else
            {
                actionId = matched!.Value.RowId;
                actionName = matched.Value.Name.ExtractText();
            }

            _settings!.Entries.Add(new FlashEntry
            {
                TriggerType = FlashTriggerType.Action,
                ActionId = actionId,
                ActionName = actionName,
                UseDuration = true,
                DurationSeconds = 2f,
            });
            SaveSettings();

            _newActionSearch = string.Empty;
            _newActionIdOverride = 0;
        }

        ImGui.EndDisabled();
    }

    private static void DrawMatchPreview(string? name, uint? rowId, string kind, string search)
    {
        if (name is not null && rowId is not null)
        {
            ImGui.TextColored(new Vector4(0.7f, 0.9f, 1f, 1f), $"Matched: {name} (id {rowId})");
        }
        else if (!string.IsNullOrWhiteSpace(search))
        {
            ImGui.TextColored(
                new Vector4(1f, 0.6f, 0.4f, 1f),
                $"No {kind} match yet - keep typing or use the id override.");
        }
    }

    private void DrawEntryTable()
    {
        var entries = _settings!.Entries;
        if (entries.Count == 0)
        {
            ImGui.TextDisabled("No mappings configured yet.");
            return;
        }

        if (!ImGui.BeginTable(
                "##flashEntries",
                7,
                ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            return;
        }

        ImGui.TableSetupColumn("##flashMove", ImGuiTableColumnFlags.WidthFixed, 44f);
        ImGui.TableSetupColumn("On", ImGuiTableColumnFlags.WidthFixed, 28f);
        ImGui.TableSetupColumn("Trigger", ImGuiTableColumnFlags.WidthStretch, 3f);
        ImGui.TableSetupColumn("Delay (s)", ImGuiTableColumnFlags.WidthFixed, 90f);
        ImGui.TableSetupColumn("Limit", ImGuiTableColumnFlags.WidthFixed, 30f);
        ImGui.TableSetupColumn("Duration (s)", ImGuiTableColumnFlags.WidthFixed, 90f);
        ImGui.TableSetupColumn("##flashRemove", ImGuiTableColumnFlags.WidthFixed, 32f);
        ImGui.TableHeadersRow();

        var toRemove = -1;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            ImGui.PushID(i);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.BeginDisabled(i == 0);
            if (ImGui.SmallButton("^##flashUp"))
            {
                (entries[i], entries[i - 1]) = (entries[i - 1], entries[i]);
                SaveSettings();
            }

            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(i == entries.Count - 1);
            if (ImGui.SmallButton("v##flashDown"))
            {
                (entries[i], entries[i + 1]) = (entries[i + 1], entries[i]);
                SaveSettings();
            }

            ImGui.EndDisabled();

            ImGui.TableNextColumn();
            var rowEnabled = entry.Enabled;
            if (ImGui.Checkbox("##flashEnabled", ref rowEnabled))
            {
                entry.Enabled = rowEnabled;
                SaveSettings();
            }

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(entry.TriggerLabel);

            ImGui.TableNextColumn();
            var triggerDelay = entry.TriggerDelaySeconds;
            ImGui.SetNextItemWidth(Theme.Px(80f));
            if (ImGui.DragFloat("##flashDelay", ref triggerDelay, 0.1f, 0f, 60f, "%.1f"))
            {
                entry.TriggerDelaySeconds = triggerDelay;
                entry.Normalize();
                SaveSettings();
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("How long to wait after the trigger fires before gear changes.");

            ImGui.TableNextColumn();
            var useDuration = entry.UseDuration;
            ImGui.BeginDisabled(entry.TriggerType == FlashTriggerType.Action);
            if (ImGui.Checkbox("##flashUseDuration", ref useDuration))
            {
                entry.UseDuration = useDuration;
                SaveSettings();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(entry.TriggerType == FlashTriggerType.Action
                    ? "Action triggers always use a duration - there is no animation end to detect."
                    : "If off, gear reverts when the animation finishes. If on, it also force-reverts after the duration.");
            }

            ImGui.EndDisabled();

            ImGui.TableNextColumn();
            ImGui.BeginDisabled(!entry.UseDuration && entry.TriggerType != FlashTriggerType.Action);
            var duration = entry.DurationSeconds;
            ImGui.SetNextItemWidth(Theme.Px(80f));
            if (ImGui.DragFloat("##flashDuration", ref duration, 0.1f, 0f, 300f, "%.1f"))
            {
                entry.DurationSeconds = duration;
                entry.Normalize();
                SaveSettings();
            }

            ImGui.EndDisabled();

            ImGui.TableNextColumn();
            if (ImGui.Button("X##flashRemove"))
                toRemove = i;

            ImGui.PopID();
        }

        ImGui.EndTable();

        if (toRemove >= 0)
        {
            entries.RemoveAt(toRemove);
            SaveSettings();
        }
    }

    private void DrawDebugWindow()
    {
        if (!_debugWindowOpen || _debugLog is null)
            return;

        ImGui.SetNextWindowSize(new Vector2(520, 400), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Flash Debug Log###flashVaultDebug", ref _debugWindowOpen))
        {
            ImGui.End();
            return;
        }

        ImGui.TextWrapped(
            "Every emote or action you use appears here with its exact id and name. Use it to confirm " +
            "detection and to find ids for the override fields. Only your own local-player triggers are " +
            "listed; other players' emotes are not.");

        if (ImGui.Button("Clear##flashDebugClear"))
            _debugLog.Clear();

        ImGui.SameLine();
        ImGui.TextDisabled($"{_debugLog.Count} entries (newest first, capped at {FlashDebugLog.MaxEntries})");
        ImGui.Separator();

        if (!ImGui.BeginTable(
                "##flashDebugTable",
                5,
                ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY))
        {
            ImGui.End();
            return;
        }

        ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed, 70f);
        ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.WidthFixed, 55f);
        ImGui.TableSetupColumn("ID", ImGuiTableColumnFlags.WidthFixed, 110f);
        ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableSetupColumn("Matched", ImGuiTableColumnFlags.WidthFixed, 60f);
        ImGui.TableHeadersRow();

        var entries = _debugLog.Snapshot();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            ImGui.PushID(i);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(entry.Time.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(entry.Source);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(entry.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ImGui.SameLine();
            if (ImGui.SmallButton("Copy"))
                ImGui.SetClipboardText(entry.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(entry.Name);

            ImGui.TableNextColumn();
            ImGui.TextColored(
                entry.Matched ? new Vector4(0.4f, 1f, 0.4f, 1f) : new Vector4(0.6f, 0.6f, 0.6f, 1f),
                entry.Matched ? "Yes" : "No");

            ImGui.PopID();
        }

        ImGui.EndTable();
        ImGui.End();
    }

    private void SaveSettings()
    {
        if (_settings is null || _context is null)
            return;

        _settings.SaveTo(_context.Settings);
        _context.SaveSettings();
    }

    private void Print(string message) => _context?.ChatGui.Print($"[{Plugin.DisplayName}] {message}");

    private void PrintError(string message) => _context?.ChatGui.PrintError($"[{Plugin.DisplayName}] {message}");
}

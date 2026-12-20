using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.Tweaks;

/// <summary>
/// Shared lifecycle and UI for a Tweaks module. A module hosts a list of independent
/// <see cref="TweakDefinition"/> options, each with its own toggle and settings.
/// </summary>
internal abstract class TweaksModuleBase : IVaultModule, IModuleCommandHandler
{
    private readonly List<TweakDefinition> _tweaks = [];
    private readonly Dictionary<string, bool> _expandedSettings = new(StringComparer.Ordinal);
    private ModuleContext? _context;
    private bool _suspended;
    private long _nextConflictCheck;
    private bool _disposed;

    protected TweaksModuleBase(ModuleMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Metadata = metadata;
    }

    public ModuleMetadata Metadata { get; }

    protected ModuleContext? Context => _context;

    protected IReadOnlyList<TweakDefinition> Tweaks => _tweaks;

    /// <summary>Internal name of the plugin this module is ported from.</summary>
    protected abstract string OriginalPluginInternalName { get; }

    /// <summary>Loads and, if necessary, imports the module settings exactly once.</summary>
    protected abstract void LoadSettings(ModuleContext context);

    /// <summary>Builds the tweak instances. Called once per module start.</summary>
    protected abstract IEnumerable<TweakDefinition> CreateTweaks(ModuleContext context, JObject settings);

    public void Initialize(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _context = context;
        LoadSettings(context);

        // Decide the conflict before any tweak runs: enabling first would briefly install
        // hooks and patches while the original plugin is already loaded.
        _suspended = IsOriginalPluginActive();
        if (_suspended)
        {
            _context.PluginLog.Warning(
                $"The original {OriginalPluginInternalName} plugin is active. The vault's tweaks are paused.");
        }

        _nextConflictCheck = Environment.TickCount64 + 1000;

        foreach (var tweak in CreateTweaks(context, context.Settings))
        {
            _tweaks.Add(tweak);
            tweak.SetSuspended(_suspended);
            tweak.SetEnabled(tweak.Enabled);
        }

        OnSuspensionChanged(_suspended);
        context.SubscribeFrameworkUpdate(OnFrameworkUpdate);
    }

    public void DrawSettings()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_context is null)
            return;

        if (_suspended)
        {
            ImGui.TextColored(
                new Vector4(1f, 0.35f, 0.35f, 1f),
                "The original plugin is active. These options are paused until it is unloaded.");
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        DrawModuleStatus();

        foreach (var tweak in _tweaks)
        {
            using (Widgets.BeginSettingsTable($"##{Metadata.Id}Option_{tweak.Id}", 260f))
            {
                var enabled = tweak.Enabled;
                if (Widgets.ToggleRow(tweak.Name, tweak.Description, ref enabled))
                {
                    tweak.SetEnabled(enabled);
                    SaveSettings();
                }
            }

            if (!tweak.Active || !tweak.HasSettings)
                continue;

            var key = $"{Metadata.Id}:{tweak.Id}";
            var expanded = _expandedSettings.TryGetValue(key, out var stored) && stored;
            ImGui.Indent();
            if (Widgets.CollapsibleHeader(
                    $"tweakSettings_{key}",
                    FontAwesomeIcon.Cog,
                    "Settings",
                    expanded,
                    string.Empty))
            {
                expanded = !expanded;
                _expandedSettings[key] = expanded;
            }

            if (expanded)
            {
                ImGui.Indent();
                tweak.DrawSettings();
                ImGui.Unindent();
            }

            ImGui.Unindent();
            ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        }

        DrawModuleFooter();
    }

    public void ExecuteCommand(string arguments)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var command = arguments?.Trim() ?? string.Empty;
        var separator = command.IndexOf(' ', StringComparison.Ordinal);
        var verb = (separator < 0 ? command : command[..separator]).ToUpperInvariant();
        var rest = separator < 0 ? string.Empty : command[(separator + 1)..].Trim();

        switch (verb)
        {
            case "":
                VaultUi.ShowModule(Metadata.Id);
                return;
            case "LIST":
                Print($"{_tweaks.Count(tweak => tweak.Enabled)}/{_tweaks.Count} options enabled:");
                foreach (var tweak in _tweaks)
                    Print($"{(tweak.Enabled ? "[on]" : "[off]")} {tweak.Id} - {tweak.Name}");
                return;
            case "ON" when TryFindTweak(rest, out var enable):
                enable.SetEnabled(true);
                SaveSettings();
                Print($"{enable.Name} enabled.");
                return;
            case "OFF" when TryFindTweak(rest, out var disable):
                disable.SetEnabled(false);
                SaveSettings();
                Print($"{disable.Name} disabled.");
                return;
            case "HELP":
                Print("Commands:");
                Print($"/azu {Metadata.CommandName} - Open the settings in the vault");
                Print($"/azu {Metadata.CommandName} list - List every option and its state");
                Print($"/azu {Metadata.CommandName} on <id> - Enable one option");
                Print($"/azu {Metadata.CommandName} off <id> - Disable one option");
                return;
            default:
                foreach (var tweak in _tweaks)
                {
                    if (tweak.Active && tweak.TryExecuteCommand(verb, rest))
                        return;
                }

                PrintError($"Invalid usage: /azu {Metadata.CommandName} [list|on <id>|off <id>|help]");
                return;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        for (var i = _tweaks.Count - 1; i >= 0; i--)
            _tweaks[i].Dispose();
        _tweaks.Clear();
    }

    protected virtual void DrawModuleStatus()
    {
    }

    /// <summary>
    /// Called when the module is paused or resumed because the original plugin was loaded or
    /// unloaded. Override to register or release compatibility IPC.
    /// </summary>
    protected virtual void OnSuspensionChanged(bool suspended)
    {
    }

    protected virtual void DrawModuleFooter()
    {
    }

    /// <summary>Returns the persisted settings object of one tweak, creating it when necessary.</summary>
    protected static JObject FeatureConfig(JObject settings, string tweakId)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(tweakId);

        if (settings["Features"] is not JObject features)
        {
            features = new JObject();
            settings["Features"] = features;
        }

        if (features[tweakId] is not JObject config)
        {
            config = new JObject();
            features[tweakId] = config;
        }

        return config;
    }

    protected void SaveSettings()
    {
        if (_context is null)
            return;

        _context.SaveSettings();
    }

    protected bool TryFindTweak(string id, out TweakDefinition tweak)
    {
        tweak = _tweaks.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase))!;
        return tweak is not null;
    }

    protected void Print(string message) => _context?.ChatGui.Print($"[{Plugin.DisplayName}] {message}");

    protected void PrintError(string message) => _context?.ChatGui.PrintError($"[{Plugin.DisplayName}] {message}");

    private void OnFrameworkUpdate() => RefreshConflictState(force: false);

    private bool IsOriginalPluginActive()
        => _context is not null && _context.PluginInterface.InstalledPlugins.Any(plugin =>
            plugin.IsLoaded
            && string.Equals(plugin.InternalName, OriginalPluginInternalName, StringComparison.Ordinal));

    private void RefreshConflictState(bool force)
    {
        if (_context is null)
            return;

        var now = Environment.TickCount64;
        if (!force && now < _nextConflictCheck)
            return;

        _nextConflictCheck = now + 1000;
        var conflict = IsOriginalPluginActive();
        if (conflict == _suspended)
            return;

        _suspended = conflict;
        foreach (var tweak in _tweaks)
            tweak.SetSuspended(conflict);

        OnSuspensionChanged(conflict);

        if (conflict)
        {
            _context.PluginLog.Warning(
                $"The original {OriginalPluginInternalName} plugin is active. The vault's tweaks are paused.");
        }
        else
        {
            _context.PluginLog.Information(
                $"The original {OriginalPluginInternalName} plugin is no longer active. The vault's tweaks resume.");
        }
    }
}

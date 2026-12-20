using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;

namespace AzusSecretVault.FateToolkit;

/// <summary>The floating FATE tracker window of the Fate Tool Kit module.</summary>
internal sealed unsafe class FateToolkitWindow
{
    private readonly ModuleContext _context;
    private readonly FateToolkitSettings _settings;
    private readonly FateToolkitGrind _grind;
    private readonly FateToolkitIpc _ipc;
    private readonly Func<uint, string> _nameLookup;
    private readonly Action _saveSettings;
    private bool _visible;

    public FateToolkitWindow(
        ModuleContext context,
        FateToolkitSettings settings,
        FateToolkitGrind grind,
        FateToolkitIpc ipc,
        Func<uint, string> nameLookup,
        Action saveSettings)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(grind);
        ArgumentNullException.ThrowIfNull(ipc);
        ArgumentNullException.ThrowIfNull(nameLookup);
        ArgumentNullException.ThrowIfNull(saveSettings);

        _context = context;
        _settings = settings;
        _grind = grind;
        _ipc = ipc;
        _nameLookup = nameLookup;
        _saveSettings = saveSettings;
    }

    public bool Visible
    {
        get => _visible;
        set => _visible = value;
    }

    public void Toggle() => _visible = !_visible;

    public void Draw()
    {
        if (!_visible)
            return;

        ImGui.SetNextWindowSize(new Vector2(560, 420), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("FATE Tracker##azusVaultFateTracker", ref _visible))
        {
            ImGui.End();
            return;
        }

        try
        {
            DrawHeader();
            ImGui.Separator();
            DrawFateList();
        }
        finally
        {
            ImGui.End();
        }
    }

    private void DrawHeader()
    {
        if (ImGui.Button(_grind.Running ? "Stop" : "Start"))
            _grind.Toggle();

        ImGui.SameLine();
        ImGui.TextColored(
            _grind.Running ? new Vector4(0.4f, 0.85f, 0.4f, 1f) : new Vector4(0.7f, 0.7f, 0.7f, 1f),
            $"State: {_grind.CurrentState}");

        ImGui.SameLine();
        ImGui.Text($"Completed: {_grind.CompletedCount.ToString(CultureInfo.InvariantCulture)}");

        if (_grind.RemainingUntilCompleted is { } remaining)
        {
            ImGui.SameLine();
            ImGui.Text($"Remaining: {remaining.ToString(CultureInfo.InvariantCulture)}");
        }

        ImGui.SameLine();
        if (ImGui.Button($"Mode: {_grind.GetCurrentMode().DisplayName}##fateMode"))
            ImGui.OpenPopup("##fateModePopup");

        using (var popup = ImRaii.Popup("##fateModePopup"))
        {
            if (popup)
            {
                foreach (var mode in FateGrindModes.All)
                {
                    if (!ImGui.Selectable(mode.DisplayName, mode.DisplayName == _settings.SelectedModeId))
                        continue;

                    _settings.SelectedModeId = mode.DisplayName;
                    _saveSettings();
                    ImGui.CloseCurrentPopup();
                }
            }
        }

        var modeRemaining = _grind.GetCurrentMode().GetRemainingDisplay(_grind);
        if (!string.IsNullOrEmpty(modeRemaining))
        {
            ImGui.SameLine();
            ImGui.TextDisabled(modeRemaining);
        }
    }

    private void DrawFateList()
    {
        var player = _context.ObjectTable.LocalPlayer;
        var hasTwist = FateTracker.HasTwistOfFate(player);
        var position = player?.Position ?? Vector3.Zero;
        var fates = FateTracker.Enumerate(FFXIVClientStructs.FFXIV.Client.Game.Fate.FateManager.Instance(), _nameLookup)
            .ToList();

        if (fates.Count == 0)
        {
            ImGui.TextDisabled("No FATEs in this zone.");
            return;
        }

        var available = fates.Where(fate => FateTracker.IsEligible(fate, _settings)).ToList();
        var unavailable = fates.Where(fate => !FateTracker.IsEligible(fate, _settings)).ToList();
        var ordered = FateTracker.ApplySortOrder(available, _settings.SortOrder, position, hasTwist)
            .Concat(FateTracker.ApplySortOrder(unavailable, _settings.SortOrder, position, hasTwist));

        foreach (var fate in ordered)
        {
            DrawFateRow(fate, position, available.Contains(fate));
        }
    }

    private void DrawFateRow(FateSnapshot fate, Vector3 playerPosition, bool isAvailable)
    {
        using var id = ImRaii.PushId($"fate_{fate.Id}");

        var displayName = FateTracker.FormatDisplayName(fate, _settings.DisplayNameFormat);
        var width = Math.Max(1f, ImGui.GetContentRegionAvail().X);
        var nameWidth = Math.Min(220f, width * 0.4f);
        var progressWidth = Math.Max(1f, width - nameWidth - ImGui.GetStyle().ItemSpacing.X);

        if (fate.HasBonus)
        {
            ImGui.TextColored(new Vector4(1f, 0.8f, 0.2f, 1f), "★");
            ImGui.SameLine(0f, 0f);
        }

        if (ImGui.Button(displayName, new Vector2(nameWidth, 0)))
            MoveTo(fate);

        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            ToggleBlacklist(fate);

        DrawTooltip(fate, displayName, isAvailable);

        ImGui.SameLine();
        using (var color = ImRaii.PushColor(ImGuiCol.PlotHistogram, _settings.BarColour))
            ImGui.ProgressBar(fate.Progress / 100f, new Vector2(progressWidth, ImGui.GetFrameHeight()), $"{fate.Progress}%");
    }

    private void MoveTo(FateSnapshot fate)
    {
        _ipc.PathfindAndMoveTo(fate.Position, _context.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InFlight]);
    }

    private void ToggleBlacklist(FateSnapshot fate)
    {
        if (!_settings.Blacklist.TryGetValue(FateTracker.OverworldTypeKey, out var ids))
            _settings.Blacklist[FateTracker.OverworldTypeKey] = ids = [];

        if (!ids.Add(fate.Id))
            ids.Remove(fate.Id);
        _saveSettings();
    }

    private void DrawTooltip(FateSnapshot fate, string displayName, bool isAvailable)
    {
        if (!ImGui.IsItemHovered())
            return;

        var builder = new StringBuilder();
        var time = fate.TimeRemaining >= 0
            ? TimeSpan.FromSeconds(fate.TimeRemaining).ToString(@"mm\:ss", CultureInfo.InvariantCulture)
            : "∞";
        var distance = _context.ObjectTable.LocalPlayer is { } player
            ? Vector3.Distance(player.Position, fate.Position).ToString("F1", CultureInfo.InvariantCulture)
            : "?";

        builder.AppendLine(CultureInfo.InvariantCulture, $"{displayName}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Rule: {fate.Rule}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"State: {fate.State}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Progress: {fate.Progress}%");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Time: {time}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Distance: {distance}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Will be automated? {isAvailable}");
        builder.Append("Right-click to blacklist this FATE.");

        ImGui.SetTooltip(builder.ToString());
    }
}

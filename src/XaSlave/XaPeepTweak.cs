using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.UI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.XaSlave;

/// <summary>
/// Tracks nearby players who target you and reports them in a list window, in chat and with an
/// on-screen overlay. Port of XA Slave's XA Peep without its database history.
/// </summary>
internal sealed unsafe class XaPeepTweak : XaTweak
{
    public const string FeatureId = "XAPeep";

    private const int MaxTrackedPlayers = 200;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan SoundCooldown = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan CenterNotificationDuration = TimeSpan.FromSeconds(3);
    private static readonly Vector4 DefaultTargeterColor = new(0.68f, 0.35f, 0.94f, 0.95f);

    private readonly Dictionary<ulong, TargeterState> _active = [];
    private readonly Dictionary<string, TrackedPlayer> _tracked = new(StringComparer.OrdinalIgnoreCase);

    private long _lastPoll;
    private long _lastSound;
    private string _notificationText = string.Empty;
    private long _notificationUntil;
    private bool _windowVisible;

    public XaPeepTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "XA Peep";

    public override string Description =>
        "Tracks nearby players who target you, shows them in a list window and can notify you in chat, on screen or with a sound.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        OnFramework(Poll);
        Track(Context.SubscribeUiDraw(Draw));
        _lastPoll = 0;
        _windowVisible = GetBool("AutoOpenWindow", false) || GetBool("WindowOpen", false);
    }

    protected override void OnDisable()
    {
        FinalizeAll();
        XaPeepSound.Stop();
        _notificationText = string.Empty;
        _notificationUntil = 0;
    }

    public override void DrawSettings()
    {
        using (Widgets.BeginSettingsTable($"##{FeatureId}Options", 260f))
        {
            DrawToggle("Log party members", "LogParty", false);
            DrawToggle("Log alliance members", "LogAlliance", false);
            DrawToggle("Log players in combat", "LogInCombat", false);
            DrawToggle("Log inside duties", "LogInDuty", false);
            DrawToggle("Chat notification", "ShowChatNotification", true);
            DrawToggle("Center notification", "ShowCenterNotification", true);

            var playSound = GetBool("PlaySound", GetInt("SoundEffectId", 0) > 0);
            if (Widgets.ToggleRow("Play alert sound", null, ref playSound))
            {
                SetValue("PlaySound", playSound);
                SaveConfig();
            }

            var sound = GetInt("SoundEffectId", 0);
            Widgets.Row("Alert sound", "0 = none, 1-16 = tone", () =>
            {
                ImGui.SetNextItemWidth(100f);
                if (ImGui.InputInt("##peepSound", ref sound))
                {
                    SetValue("SoundEffectId", Math.Clamp(sound, 0, 16));
                    SaveConfig();
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("Preview##peepPreview"))
                    PlayConfiguredSound();
            });

            var volume = GetFloat("SoundVolume", 0.45f);
            Widgets.Row("Sound volume", null, () =>
            {
                ImGui.SetNextItemWidth(160f);
                if (ImGui.SliderFloat("##peepVolume", ref volume, 0f, 1f))
                {
                    SetValue("SoundVolume", volume);
                    SaveConfig();
                }
            });
        }

        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));

        using (Widgets.BeginSettingsTable($"##{FeatureId}Display", 260f))
        {
            DrawToggle("Show the summary card near you", "DisplayLineWhenTargetingMe", true);
            DrawToggle("Draw a line to targeters", "ShowTargeterLine", true);
            DrawToggle("Draw a dot on targeters", "ShowTargeterDot", true);
            DrawToggle("Show a name card on targeters", "ShowTargetersCard", true);

            var lineColor = GetColor("TargeterLineColor", DefaultTargeterColor);
            Widgets.Row("Line color", null, () =>
            {
                if (ImGui.ColorEdit4("##peepLineColor", ref lineColor))
                {
                    SetColor("TargeterLineColor", lineColor);
                    SaveConfig();
                }
            });

            var dotColor = GetColor("TargeterDotColor", DefaultTargeterColor);
            Widgets.Row("Dot color", null, () =>
            {
                if (ImGui.ColorEdit4("##peepDotColor", ref dotColor))
                {
                    SetColor("TargeterDotColor", dotColor);
                    SaveConfig();
                }
            });

            var dotSize = GetFloat("TargeterDotSize", 4f);
            Widgets.Row("Dot size", null, () =>
            {
                ImGui.SetNextItemWidth(160f);
                if (ImGui.SliderFloat("##peepDotSize", ref dotSize, 1f, 15f))
                {
                    SetValue("TargeterDotSize", dotSize);
                    SaveConfig();
                }
            });

            var autoOpen = GetBool("AutoOpenWindow", false);
            if (Widgets.ToggleRow("Open the list window on start", null, ref autoOpen))
            {
                SetValue("AutoOpenWindow", autoOpen);
                SaveConfig();
            }

            var locked = GetBool("WindowLocked", false);
            if (Widgets.ToggleRow("Lock the list window", null, ref locked))
            {
                SetValue("WindowLocked", locked);
                SaveConfig();
            }
        }

        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        if (ImGui.Button(_windowVisible ? "Hide XA Peep list##peepToggle" : "Show XA Peep list##peepToggle"))
            ToggleWindow();
    }

    private void ToggleWindow()
    {
        _windowVisible = !_windowVisible;
        SetValue("WindowOpen", _windowVisible);
        SaveConfig();
    }

    private void DrawToggle(string label, string key, bool fallback)
    {
        var value = GetBool(key, fallback);
        if (!Widgets.ToggleRow(label, null, ref value))
            return;

        SetValue(key, value);
        SaveConfig();
    }

    private void Poll()
    {
        var now = Environment.TickCount64;
        if (now - _lastPoll < PollInterval.TotalMilliseconds)
            return;
        _lastPoll = now;

        var localPlayer = Context.ObjectTable.LocalPlayer;
        if (!Context.IsLoggedIn || localPlayer is null)
        {
            FinalizeAll();
            return;
        }

        if (!GetBool("LogInDuty", false) && Context.Condition[ConditionFlag.BoundByDuty])
        {
            FinalizeAll();
            return;
        }

        var seen = new HashSet<ulong>();
        foreach (var obj in Context.ObjectTable)
        {
            if (obj is not IPlayerCharacter player || player.GameObjectId == localPlayer.GameObjectId)
                continue;
            if (player.TargetObjectId != localPlayer.GameObjectId)
                continue;
            if (!GetBool("LogParty", false) && player.StatusFlags.HasFlag(StatusFlags.PartyMember))
                continue;
            if (!GetBool("LogAlliance", false) && player.StatusFlags.HasFlag(StatusFlags.AllianceMember))
                continue;
            if (!GetBool("LogInCombat", false) && player.StatusFlags.HasFlag(StatusFlags.InCombat))
                continue;

            seen.Add(player.GameObjectId);
            if (!_active.TryGetValue(player.GameObjectId, out var state))
            {
                state = new TargeterState(player.GameObjectId, DisplayName(player), DateTime.UtcNow, player.Position);
                _active[player.GameObjectId] = state;
                OnNewTargeter(state);
            }
            else
            {
                state.LastSeenUtc = DateTime.UtcNow;
                state.Position = player.Position;
            }
        }

        foreach (var id in _active.Keys.Where(id => !seen.Contains(id)).ToArray())
            Finalize(id);
    }

    private static string DisplayName(IPlayerCharacter player)
    {
        var name = player.Name.TextValue.ToString();
        var world = player.HomeWorld.Value.Name.ToString();
        return world.Length == 0 ? name : $"{name}@{world}";
    }

    private static string CompactName(string displayName)
    {
        var at = displayName.IndexOf('@', StringComparison.Ordinal);
        return at > 0 ? displayName[..at] : displayName;
    }

    private void OnNewTargeter(TargeterState state)
    {
        if (GetBool("ShowChatNotification", true))
            Context.ChatGui.Print($"[{Plugin.DisplayName}] {state.DisplayName} is targeting you.");

        if (GetBool("ShowCenterNotification", true))
        {
            _notificationText = $"{state.DisplayName} is targeting you";
            _notificationUntil = Environment.TickCount64 + (long)CenterNotificationDuration.TotalMilliseconds;
        }

        if (GetBool("PlaySound", GetInt("SoundEffectId", 0) > 0)
            && Environment.TickCount64 - _lastSound >= SoundCooldown.TotalMilliseconds)
        {
            _lastSound = Environment.TickCount64;
            PlayConfiguredSound();
        }
    }

    private void PlayConfiguredSound()
    {
        var soundId = Math.Clamp(GetInt("SoundEffectId", 0), 0, 16);
        if (soundId == 0)
            return;

        if (!XaPeepSound.TryPlay(soundId, GetFloat("SoundVolume", 0.45f), Context.PluginLog))
        {
            try
            {
                // The game's own sound ids start at 0x24 for the first alert tone.
                UIGlobals.PlaySoundEffect((uint)(0x24 + soundId));
            }
#pragma warning disable CA1031 // A failing native sound call must not break the framework callback.
            catch (Exception ex)
            {
                Context.PluginLog.Warning(ex, $"{Id}: the alert sound could not be played.");
            }
#pragma warning restore CA1031
        }
    }

    private void FinalizeAll()
    {
        foreach (var id in _active.Keys.ToArray())
            Finalize(id);
    }

    private void Finalize(ulong id)
    {
        if (!_active.Remove(id, out var state))
            return;

        var now = DateTime.UtcNow;
        var duration = Math.Max(0d, (now - state.StartedUtc).TotalSeconds);

        if (!_tracked.TryGetValue(state.DisplayName, out var tracked))
        {
            tracked = new TrackedPlayer(state.DisplayName) { FirstTargetedUtc = state.StartedUtc };
            _tracked[state.DisplayName] = tracked;
        }

        tracked.TotalCount++;
        tracked.TotalSeconds += duration;
        tracked.LastTargetedUtc = now;

        TrimTrackedPlayers();
    }

    private void TrimTrackedPlayers()
    {
        if (_tracked.Count <= MaxTrackedPlayers)
            return;

        var liveNames = _active.Values.Select(state => state.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var oldest = _tracked.Values
            .Where(player => !liveNames.Contains(player.DisplayName))
            .OrderBy(player => player.LastTargetedUtc)
            .FirstOrDefault();
        if (oldest is not null)
            _tracked.Remove(oldest.DisplayName);
    }

    private void Draw()
    {
        DrawCenterNotification();
        DrawTargeterOverlay();

        if (!_windowVisible)
            return;

        var flags = ImGuiWindowFlags.None;
        if (GetBool("WindowLocked", false))
            flags |= ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove;

        ImGui.SetNextWindowSize(new Vector2(460f, 360f), ImGuiCond.FirstUseEver);
        var open = _windowVisible;
        var begun = ImGui.Begin("XA Peep##azusVaultXaPeep", ref open, flags);
        try
        {
            if (begun)
                DrawWindowContents();
        }
        finally
        {
            ImGui.End();
        }

        if (open != _windowVisible)
        {
            _windowVisible = open;
            SetValue("WindowOpen", _windowVisible);
            SaveConfig();
        }
    }

    private void DrawCenterNotification()
    {
        if (Environment.TickCount64 >= _notificationUntil || _notificationText.Length == 0)
            return;

        var viewport = ImGui.GetMainViewport();
        var center = viewport.Pos + (viewport.Size * 0.5f);
        var drawList = ImGui.GetForegroundDrawList();
        DrawTag(
            drawList,
            center - (ImGui.CalcTextSize(_notificationText) * 0.5f) - (new Vector2(12f, 8f) * ImGuiHelpers.GlobalScale),
            _notificationText,
            ImGui.GetColorU32(new Vector4(0.82f, 0.49f, 0.96f, 1f)),
            ImGui.GetColorU32(new Vector4(0.19f, 0.06f, 0.24f, 0.88f)),
            ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.65f)));
    }

    private void DrawTargeterOverlay()
    {
        if (_active.Count == 0 || !Context.IsLoggedIn)
            return;

        var localPlayer = Context.ObjectTable.LocalPlayer;
        if (localPlayer is null)
            return;
        if (!Context.GameGui.WorldToScreen(localPlayer.Position, out var localScreen))
            return;

        var showSummary = GetBool("DisplayLineWhenTargetingMe", true);
        var showLine = GetBool("ShowTargeterLine", true);
        var showDot = GetBool("ShowTargeterDot", true);
        var showCard = GetBool("ShowTargetersCard", true);
        if (!showSummary && !showLine && !showDot && !showCard)
            return;

        var drawList = ImGui.GetForegroundDrawList();
        var headerColor = ImGui.GetColorU32(new Vector4(0.82f, 0.49f, 0.96f, 1f));
        var boxColor = ImGui.GetColorU32(new Vector4(0.19f, 0.06f, 0.24f, 0.88f));
        var outlineColor = ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.65f));
        var lineColor = ImGui.GetColorU32(GetColor("TargeterLineColor", DefaultTargeterColor));
        var dotColor = ImGui.GetColorU32(GetColor("TargeterDotColor", DefaultTargeterColor));
        var dotSize = Math.Clamp(GetFloat("TargeterDotSize", 4f), 1f, 15f) * ImGuiHelpers.GlobalScale;

        if (showSummary)
        {
            var summary = _active.Count == 1
                ? "1 player is targeting you"
                : $"{_active.Count} players are targeting you";
            DrawTag(
                drawList,
                localScreen + (new Vector2(18f, -42f) * ImGuiHelpers.GlobalScale),
                summary,
                headerColor,
                boxColor,
                outlineColor);
        }

        foreach (var state in _active.Values)
        {
            if (!Context.GameGui.WorldToScreen(state.Position, out var targetScreen))
                continue;

            if (showLine)
                drawList.AddLine(localScreen, targetScreen, lineColor, 3f * ImGuiHelpers.GlobalScale);

            if (showDot)
                drawList.AddCircleFilled(targetScreen, dotSize, dotColor, 18);

            if (showCard)
            {
                var total = (_tracked.TryGetValue(state.DisplayName, out var tracked) ? tracked.TotalCount : 0) + 1;
                DrawTag(
                    drawList,
                    targetScreen + (new Vector2(12f, -10f) * ImGuiHelpers.GlobalScale),
                    $"{CompactName(state.DisplayName)} x{total.ToString(CultureInfo.InvariantCulture)}",
                    headerColor,
                    boxColor,
                    outlineColor);
            }
        }
    }

    private static void DrawTag(
        ImDrawListPtr drawList,
        Vector2 position,
        string text,
        uint textColor,
        uint backgroundColor,
        uint outlineColor)
    {
        var textSize = ImGui.CalcTextSize(text);
        var padding = new Vector2(6f, 4f) * ImGuiHelpers.GlobalScale;
        var min = position;
        var max = position + textSize + (padding * 2f);
        var rounding = 6f * ImGuiHelpers.GlobalScale;
        drawList.AddRectFilled(min, max, backgroundColor, rounding);
        drawList.AddRect(min, max, outlineColor, rounding, ImDrawFlags.None, 1f);
        drawList.AddText(position + padding, textColor, text);
    }

    private void DrawWindowContents()
    {
        var canClear = ImGui.GetIO().KeyCtrl && ImGui.GetIO().KeyShift;
        ImGui.BeginDisabled(!canClear);
        if (ImGui.Button("Clear history##peepClear"))
            _tracked.Clear();
        ImGui.EndDisabled();
        if (!canClear && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Hold Ctrl+Shift to clear the tracked history.");

        ImGui.SameLine();
        ImGui.TextUnformatted($"Currently targeting you: {_active.Count.ToString(CultureInfo.InvariantCulture)}");

        var rows = BuildRows();
        using var table = ImRaii.Table(
            "##peepTable",
            5,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
            new Vector2(-1f, -1f));
        if (!table)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 20f);
        ImGui.TableSetupColumn("Player", ImGuiTableColumnFlags.WidthStretch, 1.8f);
        ImGui.TableSetupColumn("Count", ImGuiTableColumnFlags.WidthFixed, 50f);
        ImGui.TableSetupColumn("Last seen", ImGuiTableColumnFlags.WidthFixed, 64f);
        ImGui.TableSetupColumn("Total", ImGuiTableColumnFlags.WidthFixed, 70f);
        ImGui.TableHeadersRow();

        foreach (var row in rows)
        {
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            if (row.IsLive)
                ImGui.TextColored(new Vector4(0.82f, 0.49f, 0.96f, 1f), "●");
            else
                ImGui.TextDisabled("○");

            ImGui.TableNextColumn();
            ImGui.Selectable(
                $"{row.DisplayName}##peepRow{row.DisplayName}",
                false,
                ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowDoubleClick);
            if (row.GameObjectId != 0 && ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("Double-click to target this player.");
                if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                    TargetPlayer(row.GameObjectId);
            }

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Count.ToString(CultureInfo.InvariantCulture));

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.LastSeenUtc.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture));

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(FormatDuration(row.TotalSeconds));
        }
    }

    private List<PeepRow> BuildRows()
    {
        var now = DateTime.UtcNow;
        var rows = new List<PeepRow>();
        var liveNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var state in _active.Values)
        {
            liveNames.Add(state.DisplayName);
            _tracked.TryGetValue(state.DisplayName, out var tracked);
            rows.Add(new PeepRow(
                state.DisplayName,
                true,
                (tracked?.TotalCount ?? 0) + 1,
                (tracked?.TotalSeconds ?? 0d) + Math.Max(0d, (now - state.StartedUtc).TotalSeconds),
                now,
                state.GameObjectId));
        }

        foreach (var tracked in _tracked.Values)
        {
            if (liveNames.Contains(tracked.DisplayName))
                continue;

            rows.Add(new PeepRow(
                tracked.DisplayName,
                false,
                tracked.TotalCount,
                tracked.TotalSeconds,
                tracked.LastTargetedUtc,
                0));
        }

        return rows
            .OrderByDescending(row => row.IsLive)
            .ThenByDescending(row => row.LastSeenUtc)
            .ToList();
    }

    private void TargetPlayer(ulong gameObjectId)
    {
        var target = Context.ObjectTable.FirstOrDefault(obj => obj.GameObjectId == gameObjectId);
        if (target is null)
            return;

        Context.TargetManager.Target = target;
    }

    private static string FormatDuration(double seconds)
    {
        var duration = TimeSpan.FromSeconds(Math.Max(0d, seconds));
        return duration.TotalHours >= 1
            ? duration.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
            : duration.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }

    private sealed class TargeterState(ulong gameObjectId, string displayName, DateTime startedUtc, Vector3 position)
    {
        public ulong GameObjectId { get; } = gameObjectId;
        public string DisplayName { get; } = displayName;
        public DateTime StartedUtc { get; } = startedUtc;
        public DateTime LastSeenUtc { get; set; } = startedUtc;
        public Vector3 Position { get; set; } = position;
    }

    private sealed class TrackedPlayer(string displayName)
    {
        public string DisplayName { get; } = displayName;
        public int TotalCount { get; set; }
        public double TotalSeconds { get; set; }
        public DateTime FirstTargetedUtc { get; set; }
        public DateTime LastTargetedUtc { get; set; }
    }

    private readonly record struct PeepRow(
        string DisplayName,
        bool IsLive,
        int Count,
        double TotalSeconds,
        DateTime LastSeenUtc,
        ulong GameObjectId);
}

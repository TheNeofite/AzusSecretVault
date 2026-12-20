using Dalamud.Bindings.ImGui;
using System;
using System.Linq;
using System.Numerics;

namespace AzusSecretVault.Ping;

/// <summary>The floating ping monitor and ping graph windows.</summary>
internal sealed class PingWindows
{
    private readonly PingSettings _settings;
    private readonly PingMonitor _monitor;
    private bool _cutsceneActive;

    public PingWindows(PingSettings settings, PingMonitor monitor)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(monitor);

        _settings = settings;
        _monitor = monitor;
    }

    public bool ResetMonitorPosition { get; set; }

    public bool ResetGraphPosition { get; set; }

    public void SetCutsceneActive(bool active) => _cutsceneActive = active;

    public void Draw()
    {
        if (_settings.HideOverlaysDuringCutscenes && _cutsceneActive)
            return;

        if (_settings.GraphIsVisible)
            DrawGraph();
        // The monitor and the DTR entry are independent displays; enabling one must not
        // silently hide the other.
        if (_settings.MonitorIsVisible)
            DrawMonitor();
    }

    private void DrawMonitor()
    {
        var flags = BuildWindowFlags(
            ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        try
        {
            ImGui.SetNextWindowPos(
                _settings.MonitorPosition,
                ResetMonitorPosition ? ImGuiCond.Always : ImGuiCond.FirstUseEver);
            ResetMonitorPosition = false;
            ImGui.SetNextWindowBgAlpha(_settings.MonitorBgAlpha);

            var open = ImGui.Begin("PingMonitor###vaultPingMonitor", flags);
            try
            {
                if (open)
                    DrawMonitorContents(_monitor.GetSnapshot());
            }
            finally
            {
                ImGui.End();
            }
        }
        finally
        {
            ImGui.PopStyleVar();
        }
    }

    private void DrawMonitorContents(PingSnapshot snapshot)
    {
        var color = _settings.MonitorFontColor;
        var last = snapshot.LastRtt.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var average = snapshot.AverageRtt.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var showLast = !_settings.HideLastPing;
        var showAverage = !_settings.HideAveragePing;

        if (_settings.MinimalDisplay)
        {
            var text = (showLast, showAverage) switch
            {
                (true, true) => $"{last} / {average} ms",
                (true, false) => $"{last} ms",
                (false, true) => $"{average} ms",
                _ => "Ping",
            };
            ImGui.TextColored(color, text);
        }
        else
        {
            ImGui.TextColored(color, $"Server: {snapshot.ServerAddress}");
            var parts = new List<string>(2);
            if (showLast)
                parts.Add($"Last: {last} ms");
            if (showAverage)
                parts.Add($"Avg: {average} ms");
            ImGui.TextColored(color, parts.Count == 0 ? "Ping" : string.Join(" · ", parts));
        }

        if (snapshot.Errored && !_settings.HideErrors)
            ImGui.TextColored(_settings.MonitorErrorFontColor, "Error: no ping response");
    }

    private void DrawGraph()
    {
        var flags = BuildWindowFlags(ImGuiWindowFlags.NoResize);
        ImGui.SetNextWindowPos(
            _settings.GraphPosition,
            ResetGraphPosition ? ImGuiCond.Always : ImGuiCond.FirstUseEver);
        ResetGraphPosition = false;
        ImGui.SetNextWindowSize(new Vector2(350, 230), ImGuiCond.Always);

        var open = ImGui.Begin("Ping Graph###vaultPingGraph", flags);
        try
        {
            if (!open)
                return;

            var snapshot = _monitor.GetSnapshot();
            if (snapshot.RttTimes.Length == 0)
            {
                ImGui.TextDisabled("No data yet.");
                return;
            }

            var max = snapshot.RttTimes.Max();
            var min = snapshot.RttTimes.Min();
            ImGui.PlotLines("##pingPlot", snapshot.RttTimes, graphSize: new Vector2(300, 150));

            ImGui.TextUnformatted(
                $"Min {min.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} ms · " +
                $"Avg {snapshot.AverageRtt.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} ms · " +
                $"Max {max.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} ms");
        }
        finally
        {
            ImGui.End();
        }
    }

    private ImGuiWindowFlags BuildWindowFlags(ImGuiWindowFlags flags)
    {
        if (_settings.ClickThrough)
            flags |= ImGuiWindowFlags.NoInputs;
        if (_settings.LockWindows)
            flags |= ImGuiWindowFlags.NoMove;
        return flags;
    }
}

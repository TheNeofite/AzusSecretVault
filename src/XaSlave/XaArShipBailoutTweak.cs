using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace AzusSecretVault.XaSlave;

/// <summary>
/// Closes stuck airship exploration menus while AutoRetainer multi-mode is active and resets
/// AutoRetainer's task state. Port of XA Slave's ship exploration bailout.
/// </summary>
internal sealed unsafe class XaArShipBailoutTweak : XaTweak
{
    public const string FeatureId = "ArShipExplorationBailout";

    private static readonly string[] WatchedAddons = ["AirShipExplorationResult", "SelectString"];

    private enum BailoutPhase
    {
        None,
        ClosingMenus,
        Restoring,
    }

    private readonly Dictionary<string, long> _visibleSince = new(StringComparer.Ordinal);
    private XaAutoRetainerIpc? _ipc;
    private long _lastCheck;
    private long _cooldownUntil;
    private BailoutPhase _phase;
    private long _phaseChangedAt;
    private bool _suppressedByUs;
    private bool _resumeMultiMode;

    public XaArShipBailoutTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "AutoRetainer Ship Exploration Bailout";

    public override string Description =>
        "Closes airship exploration menus that stay open during AutoRetainer multi-mode and resets the task state.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _ipc = new XaAutoRetainerIpc(Context);
        _visibleSince.Clear();
        OnFramework(Check);
    }

    protected override void OnDisable()
    {
        _visibleSince.Clear();
        RestoreAutoRetainerState();
        _phase = BailoutPhase.None;
    }

    public override void DrawSettings()
    {
        var seconds = GetInt("Seconds", 30);
        ImGui.SetNextItemWidth(120f);
        if (ImGui.InputInt("Menu visible for (seconds)##shipBailoutSeconds", ref seconds))
        {
            SetValue("Seconds", Math.Clamp(seconds, 5, 600));
            SaveConfig();
        }
    }

    private void Check()
    {
        if (_ipc is null || Environment.TickCount64 < _lastCheck + 250)
            return;

        _lastCheck = Environment.TickCount64;
        var now = _lastCheck;

        if (!Context.IsLoggedIn || Context.ObjectTable.LocalPlayer is null)
        {
            if (_phase == BailoutPhase.None)
                _visibleSince.Clear();
            return;
        }

        // The bailout runs while AutoRetainer is suspended: close the stuck menus first,
        // then reset the task state and hand suppression/multi-mode back exactly as the
        // original XA Slave flow does.
        if (_phase != BailoutPhase.None)
        {
            UpdateBailout(now);
            return;
        }

        if (now < _cooldownUntil || !_ipc.GetMultiModeEnabled())
        {
            _visibleSince.Clear();
            return;
        }

        var seconds = Math.Clamp(GetInt("Seconds", 30), 5, 600) * 1000L;
        string? triggered = null;
        foreach (var addonName in WatchedAddons)
        {
            var addon = GetAddon(addonName);
            if (addon is null || !addon->IsVisible)
            {
                _visibleSince.Remove(addonName);
                continue;
            }

            if (!_visibleSince.TryGetValue(addonName, out var since))
            {
                _visibleSince[addonName] = now;
                continue;
            }

            if (now - since >= seconds)
            {
                triggered = addonName;
                break;
            }
        }

        if (triggered is null)
            return;

        StartBailout(now, triggered);
    }

    private void StartBailout(long now, string triggered)
    {
        _visibleSince.Clear();
        _phase = BailoutPhase.ClosingMenus;
        _phaseChangedAt = now;
        _resumeMultiMode = _ipc!.GetMultiModeEnabled();
        _suppressedByUs = false;

        if (_ipc.GetSuppressed() is not true && _ipc.SetSuppressed(true))
            _suppressedByUs = true;

        Context.PluginLog.Warning(
            $"{Id}: {triggered} stayed open while AutoRetainer multi-mode was active; bailing out.");
    }

    private void UpdateBailout(long now)
    {
        if (_phaseChangedAt + 10_000 < now)
        {
            // Never leave AutoRetainer suppressed or multi-mode off after a failed bailout.
            SendCommand("/ays reset");
            RestoreAutoRetainerState();
            _phase = BailoutPhase.None;
            _cooldownUntil = now + 30_000;
            return;
        }

        switch (_phase)
        {
            case BailoutPhase.ClosingMenus:
                var anyVisible = false;
                foreach (var addonName in WatchedAddons)
                {
                    var addon = GetAddon(addonName);
                    if (addon is null || !addon->IsVisible)
                        continue;

                    addon->Close(true);
                    anyVisible = true;
                }

                if (anyVisible && _phaseChangedAt + 10_000 > now)
                    return;

                // Give the game one moment to finish closing before resetting the task state.
                if (_phaseChangedAt + 500 > now && !anyVisible)
                    return;

                SendCommand("/ays reset");
                _phase = BailoutPhase.Restoring;
                _phaseChangedAt = now;
                return;

            case BailoutPhase.Restoring:
                if (_phaseChangedAt + 1000 > now)
                    return;

                RestoreAutoRetainerState();
                _phase = BailoutPhase.None;
                _cooldownUntil = now + 30_000;
                Context.PluginLog.Information($"{Id}: bailout complete; AutoRetainer state restored.");
                return;
        }
    }

    private void RestoreAutoRetainerState()
    {
        if (_ipc is null)
            return;

        if (_suppressedByUs)
        {
            _suppressedByUs = false;
            _ipc.SetSuppressed(false);
        }

        if (_resumeMultiMode)
        {
            _resumeMultiMode = false;
            _ipc.SetMultiModeEnabled(true);
        }
    }

    private void SendCommand(string command)
    {
        var uiModule = UIModule.Instance();
        if (uiModule is null)
            return;

        using var text = new Utf8String(command);
        uiModule->ProcessChatBoxEntry(&text, nint.Zero, false);
    }
}

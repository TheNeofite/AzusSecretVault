using AzusSecretVault.Core;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Diagnostics;
using System.Globalization;
using SeStringBuilder = Lumina.Text.SeStringBuilder;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Shows the 45 second countdown after readying for a duty.</summary>
internal sealed unsafe class TimerOnDutyWaiting : SimpleTweak
{
    private Utf8String* _timeRemainingString;
    private readonly Stopwatch _stopwatch = new();
    private TimeSpan _timeOffset;

    public TimerOnDutyWaiting(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@TimerOnDutyWaiting";

    public override string Name => "Timer on Duty Waiting";

    public override string Description => "Shows the 45 second countdown after readying for a duty.";

    protected override void OnEnable()
    {
        _timeRemainingString = Utf8String.CreateEmpty();
        _stopwatch.Reset();
        _timeOffset = TimeSpan.Zero;

        OnAddon(AddonEvent.PostRequestedUpdate, "ContentsFinderConfirm", OnConfirmUpdate);
        OnAddon(AddonEvent.PostUpdate, "ContentsFinderReady", OnReadyUpdate);
    }

    protected override void OnDisable()
    {
        if (_timeRemainingString is null)
            return;

        _timeRemainingString->Dtor(true);
        _timeRemainingString = null;
    }

    private void OnConfirmUpdate(AddonEvent eventType, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon is null)
            return;

        var textNode = addon->GetTextNodeById(60);
        if (textNode is null)
            return;

        if (TimeSpan.TryParse($"0:{textNode->NodeText}", out var timeSpan))
        {
            _timeOffset = timeSpan;
            _stopwatch.Restart();
        }
    }

    private void OnReadyUpdate(AddonEvent eventType, AddonArgs args)
    {
        if (_timeRemainingString is null)
            return;

        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon is null)
            return;

        var timeRemaining = _timeOffset.Seconds - _stopwatch.Elapsed.Seconds;
        if (timeRemaining <= 0)
            return;

        var textNode = addon->GetTextNodeById(3);
        if (textNode is null)
            return;

        var addonText = Context.DataManager.GetExcelSheet<Addon>().GetRow(2780).Text;
        var builder = new SeStringBuilder();
        builder.Append(addonText);
        builder.Append(" (");
        builder.Append(timeRemaining.ToString(CultureInfo.InvariantCulture));
        builder.Append(")");
        _timeRemainingString->SetString(builder.GetViewAsSpan());
        textNode->SetText(_timeRemainingString->StringPtr);
    }
}

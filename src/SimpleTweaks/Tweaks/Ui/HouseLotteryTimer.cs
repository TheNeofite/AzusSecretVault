using AzusSecretVault.Core;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;
using System;
using System.Globalization;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Shows the remaining housing lottery time inside the timers window.</summary>
internal sealed unsafe class HouseLotteryTimer : SimpleTweak
{
    private static readonly DateTime ScheduleStartTime = new(2022, 5, 26, 15, 0, 0);
    private const bool FirstPeriodEntry = true;
    private const int EntryPeriodDays = 5;
    private const int ResultsPeriodDays = 4;

    public HouseLotteryTimer(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "UiAdjustments@HouseLotteryTimer";

    public override string Name => "Housing Lottery Timer";

    public override string Description =>
        "Show the time remaining until the current lottery period ends in the timers window.";

    protected override void OnEnable() => OnAddon(AddonEvent.PreRefresh, "ContentsInfo", OnRefresh);

    protected override void OnDisable()
    {
    }

    private static void OnRefresh(AddonEvent eventType, AddonArgs args)
    {
        if (args is not AddonRefreshArgs refreshArgs)
            return;

        var atkValue = (AtkValue*)refreshArgs.AtkValues;
        for (var i = 0; i < refreshArgs.AtkValueCount; i++, atkValue++)
        {
            if (atkValue->Type != AtkValueType.Int || atkValue->Int != 18)
                continue;

            atkValue++;
            if (atkValue->String.Value is null || atkValue->Type != AtkValueType.ConstString)
                break;

            var displayString = SimpleTweaksUi.ReadString(atkValue->String.Value);
            if (string.IsNullOrEmpty(displayString))
                break;

            var timespan = GetLotteryTimeInfo().NextPeriodBegins;
            displayString += "  ";
            displayString += ((int)timespan.TotalHours).ToString(CultureInfo.InvariantCulture)
                + ":" + timespan.Minutes.ToString("00", CultureInfo.InvariantCulture);
            atkValue->SetManagedString(displayString);
            break;
        }
    }

    private static LotteryTimeInfo GetLotteryTimeInfo(DateTime? forUtcDate = null)
    {
        var date = forUtcDate ?? DateTime.UtcNow;
        var isEntryPeriod = FirstPeriodEntry;
        var currentPeriodStarted = new DateTime(ScheduleStartTime.Ticks);
        var nextPeriodBegins = new DateTime(ScheduleStartTime.Ticks) + TimeSpan.FromDays(EntryPeriodDays);
        while (nextPeriodBegins < date)
        {
            currentPeriodStarted = nextPeriodBegins;
            isEntryPeriod = !isEntryPeriod;
            nextPeriodBegins = currentPeriodStarted + TimeSpan.FromDays(isEntryPeriod ? EntryPeriodDays : ResultsPeriodDays);
        }

        return new LotteryTimeInfo(currentPeriodStarted, nextPeriodBegins, isEntryPeriod);
    }

    private sealed record LotteryTimeInfo(DateTime PeriodBegan, DateTime PeriodEnds, bool IsEntryPeriod)
    {
        public TimeSpan NextPeriodBegins => PeriodEnds.Subtract(DateTime.UtcNow);
    }
}

using AzusSecretVault.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.DutyState;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;
using System;
using System.Globalization;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Prints how long the current duty took when it is completed.</summary>
/// <remarks>
/// Like upstream, the timer starts with <c>IDutyState.DutyStarted</c> and prints on
/// <c>DutyCompleted</c>. When the host does not provide the duty-state service, the port falls
/// back to the <c>BoundByDuty</c> condition flag and territory changes.
/// </remarks>
internal sealed class DutyTimer : SimpleTweak
{
    private DateTime _startTimestamp = DateTime.UtcNow;
    private IDutyState? _dutyState;

    public DutyTimer(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "DutyTimer";

    public override string Name => "Duty Timer";

    public override string Description => "When completing a duty, tells you how much time the duty took.";

    protected override void OnEnable()
    {
        // Upstream always resets on a territory change, also when IDutyState is available
        // (for example when joining a duty in progress).
        OnTerritory(OnTerritoryChanged);

        _dutyState = Context.DutyState;
        if (_dutyState is not null)
        {
            _dutyState.DutyStarted += OnDutyStarted;
            _dutyState.DutyCompleted += OnDutyCompleted;
            return;
        }

        OnCondition(OnConditionChange);
    }

    protected override void OnDisable()
    {
        if (_dutyState is null)
            return;

        _dutyState.DutyStarted -= OnDutyStarted;
        _dutyState.DutyCompleted -= OnDutyCompleted;
        _dutyState = null;
    }

    private void OnDutyStarted(IDutyStateEventArgs args) => _startTimestamp = DateTime.UtcNow;

    private void OnDutyCompleted(IDutyStateEventArgs args) => PrintElapsed();

    private void OnTerritoryChanged(uint newTerritory) => _startTimestamp = DateTime.UtcNow;

    private void OnConditionChange(ConditionFlag flag, bool value)
    {
        if (flag != ConditionFlag.BoundByDuty)
            return;

        if (value)
        {
            _startTimestamp = DateTime.UtcNow;
            return;
        }

        PrintElapsed();
    }

    private void PrintElapsed()
    {
        var elapsed = DateTime.UtcNow - _startTimestamp;
        Notify("Duty Completed in: " + elapsed.ToString(@"hh\:mm\:ss\.ffff", CultureInfo.InvariantCulture));
    }
}

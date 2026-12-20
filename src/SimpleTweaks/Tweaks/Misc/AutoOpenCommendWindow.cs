using AzusSecretVault.Core;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Opens the commendation window automatically when a duty is completed.</summary>
internal sealed unsafe class AutoOpenCommendWindow : SimpleTweak
{
    private bool _hasOpenedMvp;
    private byte _throttle;
    private int _tick;

    public AutoOpenCommendWindow(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "AutoOpenCommendWindow";

    public override string Name => "Open Commendation Window Automatically";

    public override string Description => "Open the commendation window upon completion of a duty.";

    protected override void OnEnable() => OnFramework(OnUpdate);

    protected override void OnDisable()
    {
        _hasOpenedMvp = false;
        _throttle = 0;
        _tick = 0;
    }

    private void OnUpdate()
    {
        if (++_tick < 10)
            return;

        _tick = 0;
        _throttle++;

        if (Context.Condition[ConditionFlag.WatchingCutscene]
            || Context.Condition[ConditionFlag.WatchingCutscene78]
            || Context.Condition[ConditionFlag.OccupiedInCutSceneEvent])
        {
            _hasOpenedMvp = false;
            _throttle = 0;
        }

        if (_throttle <= 2)
            return;

        _throttle = 0;

        if (GetAddon("_NotificationIcMvp") is null)
        {
            _hasOpenedMvp = false;
            return;
        }

        if (_hasOpenedMvp)
            return;

        _hasOpenedMvp = true;
        TryOpenWindow();
    }

    private static void TryOpenWindow()
    {
        if (Plugin.GameGui.GetAddonByName("VoteMvp") != nint.Zero)
            return;

        var notification = GetAddon("_Notification");
        if (notification is null)
            return;

        SimpleTweaksUi.GenerateCallback(notification, 0, 11);
    }
}

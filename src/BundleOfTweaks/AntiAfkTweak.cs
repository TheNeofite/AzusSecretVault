using AzusSecretVault.Core;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.BundleOfTweaks;

/// <summary>
/// Keeps the AFK timer at zero so the game does not disconnect an idle player.
/// The upstream tweak hooks the input timer update; this port resets the same timer fields
/// once per framework update instead, which avoids a hard-coded signature.
/// </summary>
internal sealed unsafe class AntiAfkTweak : BundleTweak
{
    public const string FeatureId = "AntiAFK";

    private const uint AwayFromKeyboardOnlineStatus = 17;

    public AntiAfkTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Anti-AFK";

    public override string Description => "Prevents being kicked for being AFK.";

    protected override void OnEnable() => OnFramework(ResetAfkTimer);

    protected override void OnDisable()
    {
    }

    private void ResetAfkTimer()
    {
        var timer = InputTimerModule.Instance();
        if (timer is null)
            return;

        timer->AfkTimer = 0;
        timer->ContentInputTimer = 0;
        timer->InputTimer = 0;

        if (Context.ObjectTable.LocalPlayer is { OnlineStatus.RowId: AwayFromKeyboardOnlineStatus }
            && InfoProxyDetail.Instance() is not null)
        {
            InfoProxyDetail.Instance()->RefreshOnlineStatus();
        }
    }
}

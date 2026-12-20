using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using FFXIVClientStructs.FFXIV.Client.UI;
using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Presses the mash and keep buttons of an active-time maneuver.</summary>
internal sealed unsafe class AtmSolverTweak : TweakDefinition
{
    public const string FeatureId = "ATMSolver";

    private static readonly string[] KeepAddonNames = ["_QTEKeep", "_QTEKeepTime"];

    private readonly Random _random = new();
    private long _nextPressAt;

    public AtmSolverTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Auto Active Time Maneuver";

    public override string Description =>
        "Automatically hits a button or mashes for you when the ATM is on screen.";

    protected override void OnEnable()
    {
        _nextPressAt = Environment.TickCount64;
        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
    }

    protected override void OnDisable()
    {
        _nextPressAt = 0;
    }

    private void OnFrameworkUpdate()
    {
        // The second QTE addon is only used by some events (for example the FF16 crossover).
        var secondQte = PandoraNative.GetAddon(Context, "QTE", 2);
        var visible = PandoraNative.TryGetVisibleAddon(Context, "QTE", out _)
            || (secondQte != null && secondQte->IsVisible);

        if (!visible || Environment.TickCount64 < _nextPressAt)
            return;

        PressMashButton();
        PressKeepButton();
#pragma warning disable CA5394 // A small random delay between presses is not a security decision.
        _nextPressAt = Environment.TickCount64 + _random.Next(75, 100);
#pragma warning restore CA5394
    }

    private void PressMashButton()
    {
        var mash = PandoraNative.GetAddon<AddonQTEMash>(Context, "_QTEMash");
        if (mash == null || !mash->IsVisible || (QteState)mash->State != QteState.AcceptingInput)
            return;

        // The add-on's own mash callback does the same work as the game's press handler.
        mash->FireCallbackInt(0);
    }

    private void PressKeepButton()
    {
        foreach (var name in KeepAddonNames)
        {
            var keep = PandoraNative.GetAddon<AddonQTEKeep>(Context, name);
            if (keep != null && keep->IsVisible && (QteState)keep->State == QteState.AcceptingInput)
                keep->FireCallbackInt(0);
        }
    }

    private enum QteState : uint
    {
        Inactive = 0,
        AcceptingInput = 1,
        Ending = 2,
        AwaitingResult = 3,
    }
}

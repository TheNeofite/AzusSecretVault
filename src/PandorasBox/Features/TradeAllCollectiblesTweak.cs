using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>Adds a "Trade All" button to the collectables hand-in window.</summary>
internal sealed unsafe class TradeAllCollectiblesTweak : TweakDefinition
{
    public const string FeatureId = "TradeAllCollectibles";

    private const string ShopAddon = "CollectablesShop";

    private readonly PandoraTaskQueue _tasks;

    private bool _trading;

    public TradeAllCollectiblesTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
        _tasks = new PandoraTaskQueue(context.PluginLog);
    }

    public override string Id => FeatureId;

    public override string Name => "Trade All Collectables";

    public override string Description =>
        "Adds a Trade All button to the collectables interface for the selected collectable.";

    protected override void OnEnable()
    {
        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
        Track(Context.SubscribeUiDraw(DrawOverlay));
    }

    protected override void OnDisable()
    {
        _tasks.Abort();
        _trading = false;
    }

    private void OnFrameworkUpdate() => _tasks.Update();

    private void DrawOverlay()
    {
        var addon = PandoraNative.GetAddon(Context, ShopAddon);
        if (addon == null || !addon->IsVisible || !addon->IsFullyLoaded())
            return;

        var anchor = addon->GetNodeById(51);
        if (anchor == null)
            return;

        var label = _trading ? "Trading.\nClick to abort." : "Trade All";
        if (PandoraAddonOverlay.DrawButton(Context, "TradeAllCollectibles", addon, anchor, label, minimumSize: new System.Numerics.Vector2(110f, 32f)))
            ToggleTrade();
    }

    private void ToggleTrade()
    {
        if (!_trading)
        {
            var addon = PandoraNative.GetAddon(Context, ShopAddon);
            if (addon == null || !addon->IsVisible)
                return;

            // Don't start a run that has nothing to do; say so instead.
            if (GetTradeCount(addon) == 0)
            {
                Context.ChatGui.Print("[Azu's Secret Vault] You have nothing to trade in for the selected item.");
                return;
            }

            _trading = true;
            TryTradeAll();
        }
        else
        {
            _trading = false;
            _tasks.Abort();
        }
    }

    // How many collectables the window's hand-in list is offering.
    private static int GetTradeCount(AtkUnitBase* addon)
    {
        if (addon == null)
            return 0;

        var listNode = addon->GetNodeById(22);
        var list = listNode != null ? listNode->GetAsAtkComponentList() : null;
        return list != null ? list->ListLength : 0;
    }

    private void TryTradeAll()
    {
        var addon = PandoraNative.GetAddon(Context, ShopAddon);
        if (addon == null || !addon->IsVisible)
        {
            _trading = false;
            return;
        }

        var listCount = GetTradeCount(addon);
        if (listCount == 0)
        {
            _trading = false;
            return;
        }

        for (var i = 1; i <= listCount; i++)
        {
            _tasks.Enqueue(() =>
            {
                if (PandoraNative.GetAddon(Context, "SelectYesno") != null)
                {
                    _trading = false;
                    _tasks.Abort();
                }

                return true;
            });
            _tasks.Enqueue(() =>
            {
                var current = PandoraNative.GetAddon(Context, ShopAddon);
                if (current == null || !current->IsVisible)
                {
                    _trading = false;
                    _tasks.Abort();
                    return true;
                }

                if (PandoraNative.GetAddon(Context, "SelectYesno") != null)
                {
                    _trading = false;
                    _tasks.Abort();
                    return true;
                }

                PandoraNative.FireCallback(
                    current,
                    false,
                    new AtkValue { Type = AtkValueType.Int, Int = 15 },
                    new AtkValue { Type = AtkValueType.UInt, UInt = 0 });
                return true;
            });
            _tasks.EnqueueDelay(500);
        }

        _tasks.Enqueue(() =>
        {
            _trading = false;
            _tasks.Abort();
            return true;
        });
    }
}

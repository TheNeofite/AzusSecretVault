using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Newtonsoft.Json.Linq;
using System.Numerics;

namespace AzusSecretVault.PandorasBox.Features;

/// <summary>
/// While participating in a FATE, targets its associated enemies when the current target is
/// missing, dead or an unrelated hostile. Port of Pandora's Box "FATE Targeting Mode".
/// </summary>
internal sealed unsafe class FateTargetingTweak : TweakDefinition
{
    public const string FeatureId = "FATETargeting";

    public FateTargetingTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "FATE Targeting Mode";

    public override string Description =>
        "When in a FATE and able to participate (synced), automatically targets FATE associated enemies.";

    protected override void OnEnable()
    {
        Track(Context.SubscribeFrameworkUpdate(OnFrameworkUpdate));
    }

    protected override void OnDisable()
    {
    }

    private void OnFrameworkUpdate()
    {
        var manager = FateManager.Instance();
        if (manager is null || manager->CurrentFate is null)
            return;

        var player = Context.ObjectTable.LocalPlayer;
        if (player is null)
            return;

        var fateLevel = manager->FateDirector is null ? 0 : manager->FateDirector->FateLevel;
        if (player.Level >= fateLevel + 6)
            return;

        var fateId = manager->CurrentFate->FateId;
        var target = Context.TargetManager.Target;
        if (target is not null
            && !IsDead(target)
            && !(FateIdOf(target) == 0 && IsHostile(target)))
        {
            return;
        }

        IGameObject? nearest = null;
        var nearestDistance = float.MaxValue;
        foreach (var obj in Context.ObjectTable)
        {
            if (FateIdOf(obj) != fateId || !IsHostile(obj))
                continue;

            var distance = Vector3.DistanceSquared(obj.Position, player.Position);
            if (distance >= nearestDistance)
                continue;

            nearestDistance = distance;
            nearest = obj;
        }

        if (nearest is not null)
            Context.TargetManager.Target = nearest;
    }

    private static ushort FateIdOf(IGameObject obj)
        => ((GameObject*)obj.Address)->FateId;

    private static bool IsDead(IGameObject obj)
        => obj is IBattleChara { CurrentHp: 0 } || (obj is ICharacter character && character.IsDead);

    private static bool IsHostile(IGameObject obj)
        => obj.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.BattleNpc
        && obj is IBattleChara { CurrentHp: > 0 };
}

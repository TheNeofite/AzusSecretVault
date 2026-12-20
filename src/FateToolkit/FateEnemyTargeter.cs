using AzusSecretVault.Core;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using System;
using System.Numerics;

namespace AzusSecretVault.FateToolkit;

/// <summary>
/// Targets the nearest enemy of the FATE the player is currently in, so combat plugins have
/// a target while the automation runs. Only replaces a missing, dead or unrelated target.
/// </summary>
internal static unsafe class FateEnemyTargeter
{
    public static void Update(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var manager = FateManager.Instance();
        if (manager is null || manager->CurrentFate is null)
            return;

        var player = context.ObjectTable.LocalPlayer;
        if (player is null)
            return;

        var fateId = manager->CurrentFate->FateId;
        if (fateId == 0)
            return;

        var target = context.TargetManager.Target;
        if (target is not null
            && !IsDead(target)
            && !(FateIdOf(target) == 0 && IsHostile(target)))
        {
            return;
        }

        // Prefer enemies that are already in combat: first the ones fighting us, then the
        // ones fighting other players, and only then untouched enemies. Within one group
        // the nearest enemy wins.
        IGameObject? nearest = null;
        var nearestDistance = float.MaxValue;
        var nearestPriority = int.MaxValue;
        foreach (var obj in context.ObjectTable)
        {
            if (FateIdOf(obj) != fateId || !IsHostile(obj))
                continue;

            var priority = EngagementPriority(obj, target);
            var distance = Vector3.DistanceSquared(obj.Position, player.Position);
            if (priority > nearestPriority || (priority == nearestPriority && distance >= nearestDistance))
                continue;

            nearestPriority = priority;
            nearestDistance = distance;
            nearest = obj;
        }

        if (nearest is not null)
            context.TargetManager.Target = nearest;
    }

    /// <summary>0 = our current target, 1 = already fighting, 2 = not in combat yet.</summary>
    private static int EngagementPriority(IGameObject obj, IGameObject? currentTarget)
    {
        if (currentTarget is not null && obj.Address == currentTarget.Address)
            return 0;

        var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)obj.Address;
        return character->InCombat ? 1 : 2;
    }

    private static ushort FateIdOf(IGameObject obj)
        => ((GameObject*)obj.Address)->FateId;

    private static bool IsDead(IGameObject obj)
        => obj is IBattleChara { CurrentHp: 0 } || (obj is ICharacter character && character.IsDead);

    private static bool IsHostile(IGameObject obj)
        => obj.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.BattleNpc
        && obj is IBattleChara { CurrentHp: > 0 };
}

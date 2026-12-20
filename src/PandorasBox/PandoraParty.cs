using AzusSecretVault.Core;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.PandorasBox;

/// <summary>One member of the current party, read from the game's group manager.</summary>
internal readonly record struct PandoraPartyMember(
    ulong ContentId,
    uint EntityId,
    byte ClassJobId,
    byte Level,
    string Name,
    ushort HomeWorld);

/// <summary>Party and status access shared by the ported features.</summary>
internal static unsafe class PandoraParty
{
    private const int PartyLength = 8;
    private const int AllianceLength = 20;

    private static readonly uint[] TankJobIds = [1, 3, 19, 21, 32, 37];

    public static bool IsTankJob(uint classJobId) => Array.IndexOf(TankJobIds, classJobId) >= 0;

    public static IReadOnlyList<PandoraPartyMember> Members()
    {
        var members = new List<PandoraPartyMember>();
        var groupManager = GroupManager.Instance();
        if (groupManager == null)
            return members;

        var group = groupManager->GetGroup(false);
        if (group == null)
            return members;

        // The fixed arrays keep stale entries after a party changes; MemberCount is the
        // authoritative size (the same value Dalamud's IPartyList.Length exposes).
        var count = Math.Clamp((int)group->MemberCount, 0, PartyLength + AllianceLength);
        var partyCount = Math.Min(count, PartyLength);
        for (var i = 0; i < partyCount; i++)
            AddMember(members, group->PartyMembers[i]);

        // In an alliance the other groups are not part of the party array; the original
        // saw them through Dalamud's party list, which includes alliance members.
        var allianceCount = Math.Min(count - partyCount, AllianceLength);
        for (var i = 0; i < allianceCount; i++)
            AddMember(members, group->AllianceMembers[i]);

        return members;
    }

    public static int MemberCount()
    {
        var groupManager = GroupManager.Instance();
        var group = groupManager == null ? null : groupManager->GetGroup(false);
        return group == null ? 0 : group->MemberCount;
    }

    private static void AddMember(List<PandoraPartyMember> members, PartyMember member)
    {
        if (member.EntityId == 0)
            return;

        members.Add(new PandoraPartyMember(
            member.ContentId,
            member.EntityId,
            member.ClassJob,
            member.Level,
            member.NameString,
            member.HomeWorld));
    }

    /// <summary>Whether a party member (or the local player) currently has one of the given statuses.</summary>
    public static bool HasAnyStatus(ModuleContext context, uint entityId, IReadOnlyCollection<uint> statusIds)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(statusIds);

        foreach (var statusId in GetStatusIds(context, entityId))
        {
            if (statusIds.Contains(statusId))
                return true;
        }

        return false;
    }

    public static bool HasStatus(ModuleContext context, uint entityId, uint statusId)
    {
        ArgumentNullException.ThrowIfNull(context);
        return GetStatusIds(context, entityId).Contains(statusId);
    }

    private static List<uint> GetStatusIds(ModuleContext context, uint entityId)
    {
        var statusIds = new List<uint>();
        var groupManager = GroupManager.Instance();
        var group = groupManager == null ? null : groupManager->GetGroup(false);
        if (group != null)
        {
            foreach (var member in group->PartyMembers)
            {
                if (member.EntityId != entityId)
                    continue;

                foreach (var status in member.StatusManager.Status)
                    statusIds.Add(status.StatusId);
                return statusIds;
            }

            foreach (var member in group->AllianceMembers)
            {
                if (member.EntityId != entityId)
                    continue;

                foreach (var status in member.StatusManager.Status)
                    statusIds.Add(status.StatusId);
                return statusIds;
            }
        }

        // Fallback for objects that are not in the group manager (for example a solo player).
        if (context.ObjectTable.SearchByEntityId(entityId) is ICharacter character
            && character is IPlayerCharacter or IBattleNpc)
        {
            var battleChara =
                (FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara*)character.Address;
            foreach (var status in battleChara->StatusManager.Status)
                statusIds.Add(status.StatusId);
        }

        return statusIds;
    }

    public static bool IsDead(ModuleContext context, uint entityId)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.ObjectTable.SearchByEntityId(entityId) is ICharacter character && character.IsDead;
    }

    public static IPlayerCharacter? LocalPlayer(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.ObjectTable.LocalPlayer;
    }
}

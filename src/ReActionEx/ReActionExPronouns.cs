using AzusSecretVault.Core;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using System.Collections.Generic;
using System.Linq;

namespace AzusSecretVault.ReActionEx;

/// <summary>
/// Resolves the target ids used by the ReActionEX options. Standard ids go through the game's
/// pronoun module; the custom ids are resolved from the object table and party list.
/// </summary>
internal static unsafe class ReActionExPronouns
{
    public readonly record struct Entry(uint Id, string Name);

    private static delegate* unmanaged<PronounModule*, int, GameObject*> _getFromPronoun;
    private static bool _resolved;

    public static IReadOnlyList<Entry> Entries { get; } =
    [
        new(10_000, "Target"),
        new(10_001, "Soft target"),
        new(10_002, "UI target"),
        new(10_003, "Field target"),
        new(10_010, "Lowest HP party member"),
        new(10_011, "Lowest HP% party member"),
        new(11_000, "Dead player (out of party)"),
        new(11_001, "Dead player (in party)"),
        new(10_100, "Kardion target"),
        new(10_200, "Tank"),
        new(10_203, "Healer"),
        new(10_204, "Pure healer"),
        new(10_205, "Barrier healer"),
        new(10_206, "DPS"),
        new(10_207, "Melee DPS"),
        new(10_208, "Physical ranged DPS"),
        new(10_209, "Ranged DPS (LB)"),
        new(10_210, "Magical ranged DPS"),
    ];

    public static void EnsureResolved(ModuleContext context)
    {
        if (_resolved)
            return;

        _resolved = true;
        if (context.SigScanner.TryScanText("E8 ?? ?? ?? ?? 48 8B D8 48 85 C0 0F 85 ?? ?? ?? ?? 8D 4F DD", out var address)
            && address != nint.Zero)
        {
            var function = address + 5 + *(int*)(address + 1);
            _getFromPronoun = (delegate* unmanaged<PronounModule*, int, GameObject*>)function;
        }
        else
        {
            context.PluginLog.Warning("ReActionEX: the pronoun resolver signature was not found.");
        }
    }

    public static GameObject* GetObjectById(ModuleContext context, uint id)
    {
        EnsureResolved(context);

        if (id < 10_000)
            return GetFromGamePronoun((int)id);

        return id switch
        {
            10_000 => FromDalamud(context.TargetManager.Target),
            10_001 => FromDalamud(context.TargetManager.SoftTarget),
            10_002 => PronounModule.Instance()->UiMouseOverTarget,
            10_003 => FromDalamud(context.TargetManager.MouseOverTarget),
            10_010 => LowestHp(percent: false),
            10_011 => LowestHp(percent: true),
            11_000 => DeadOutOfParty(context),
            11_001 => DeadInParty(),
            10_100 => Kardion(context),
            10_200 => PartyByRole(1),
            10_203 => PartyByRole(4),
            10_204 => PartyByJob(6, 24, 33),
            10_205 => PartyByJob(28, 40),
            10_206 => PartyDps(),
            10_207 => PartyByRole(2),
            10_208 => PartyByRole(3),
            10_209 => PartyByLimitBreak(context, 4238),
            10_210 => PartyByLimitBreak(context, 203),
            >= 10_220 and < 10_400 => PartyByJob((byte)(id - 10_220)),
            _ => null,
        };
    }

    private static GameObject* GetFromGamePronoun(int id)
    {
        if (_getFromPronoun == null)
            return null;

        var module = PronounModule.Instance();
        return module == null ? null : _getFromPronoun(module, id);
    }

    private static GameObject* FromDalamud(Dalamud.Game.ClientState.Objects.Types.IGameObject? obj)
        => obj == null ? null : (GameObject*)obj.Address;

    private static List<nint> PartyMembers()
    {
        var result = new List<nint>(8);
        for (var i = 0; i < 8; i++)
        {
            var member = GetFromGamePronoun(43 + i);
            if (member != null)
                result.Add((nint)member);
        }

        return result;
    }

    private static IEnumerable<nint> PartyMembersExceptSelf() => PartyMembers().Skip(1);

    private static GameObject* LowestHp(bool percent)
    {
        GameObject* best = null;
        var bestValue = float.MaxValue;
        foreach (var member in PartyMembers())
        {
            var character = (Character*)(void*)member;
            if (character->MaxHealth == 0 || character->Health == 0)
                continue;

            var value = percent
                ? (float)character->Health / character->MaxHealth
                : character->Health;
            if (value >= bestValue)
                continue;

            best = (GameObject*)member;
            bestValue = value;
        }

        return best;
    }

    private static GameObject* DeadInParty()
    {
        foreach (var member in PartyMembersExceptSelf())
        {
            var character = (Character*)(void*)member;
            if (character->Health == 0
                && !character->GetStatusManager()->HasStatus(148)
                && !character->GetStatusManager()->HasStatus(2648))
                return (GameObject*)member;
        }

        return null;
    }

    private static GameObject* DeadOutOfParty(ModuleContext context)
    {
        var party = PartyMembers().ToHashSet();
        foreach (var obj in context.ObjectTable)
        {
            if (obj is not Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter
                || party.Contains(obj.Address))
                continue;

            var character = (Character*)obj.Address;
            if (character->Health == 0 && !character->GetStatusManager()->HasStatus(148))
                return (GameObject*)obj.Address;
        }

        return null;
    }

    private static GameObject* Kardion(ModuleContext context)
    {
        var player = context.ObjectTable.LocalPlayer;
        if (player is null)
            return null;

        var sourceId = player.EntityId;
        foreach (var member in PartyMembers())
        {
            if (((Character*)(void*)member)->GetStatusManager()->HasStatus(2605, sourceId))
                return (GameObject*)member;
        }

        return null;
    }

    private static GameObject* PartyByRole(byte role)
    {
        var sheet = Plugin.DataManager.GetExcelSheet<ClassJob>();
        if (sheet == null)
            return null;

        foreach (var member in PartyMembersExceptSelf())
        {
            if (sheet.GetRow(((Character*)(void*)member)->ClassJob).Role == role)
                return (GameObject*)member;
        }

        return null;
    }

    private static GameObject* PartyByJob(params byte[] jobs)
    {
        foreach (var member in PartyMembersExceptSelf())
        {
            if (jobs.Contains(((Character*)(void*)member)->ClassJob))
                return (GameObject*)member;
        }

        return null;
    }

    private static GameObject* PartyDps()
    {
        var sheet = Plugin.DataManager.GetExcelSheet<ClassJob>();
        if (sheet == null)
            return null;

        foreach (var member in PartyMembersExceptSelf())
        {
            if (sheet.GetRow(((Character*)(void*)member)->ClassJob).Role is not (1 or 4))
                return (GameObject*)member;
        }

        return null;
    }

    private static GameObject* PartyByLimitBreak(ModuleContext context, uint actionId)
    {
        var sheet = context.DataManager.GetExcelSheet<ClassJob>();
        if (sheet == null)
            return null;

        foreach (var member in PartyMembersExceptSelf())
        {
            if (sheet.GetRow(((Character*)(void*)member)->ClassJob).LimitBreak1.RowId == actionId)
                return (GameObject*)member;
        }

        return null;
    }
}

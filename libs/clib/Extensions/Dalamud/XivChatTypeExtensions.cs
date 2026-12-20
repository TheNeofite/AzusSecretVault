using Dalamud.Game.Text;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace clib.Extensions;

public static class XivChatTypeExtensions {
    extension(XivChatType type) {
        public unsafe byte? CurrentChatRule
            => TerritoryIntendedUse.GetRowOrNull((uint)GameMain.Instance()->CurrentTerritoryIntendedUseId)?.ChatRule.ValueNullable is { } rule ? GetRuleValue(rule, type) : null;

        public bool CanSend(TerritoryType territory) => territory.GetChatRule(type) is null or 2;
        public byte? GetChatRule(TerritoryType territory) => territory.GetChatRule(type);
    }

    // see ShellCommandChat*_ExecuteCommand handlers
    internal static byte? GetRuleValue(TerritoryChatRule rule, XivChatType type) => type switch {
        XivChatType.Say or XivChatType.Yell or XivChatType.StandardEmote or XivChatType.CustomEmote => rule.Public,
        XivChatType.Shout => rule.Shout,
        XivChatType.TellOutgoing or XivChatType.TellIncoming => rule.PublicTell, // the game swaps to DutyTell in some duties
        XivChatType.Party or XivChatType.CrossParty or XivChatType.Alliance => rule.Party,
        XivChatType.PvPTeam => rule.Pvp,
        XivChatType.FreeCompany or XivChatType.NoviceNetwork or >= XivChatType.Ls1 and <= XivChatType.Ls8 or XivChatType.CrossLinkShell1 or >= XivChatType.CrossLinkShell2 and <= XivChatType.CrossLinkShell8 => rule.Global,
        _ => null,
    };
}

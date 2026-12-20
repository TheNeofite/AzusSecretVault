using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace clib.Extensions;

public static unsafe class AgentLookingForGroupExtensions {
    // TODO: cs
    private static readonly delegate* unmanaged<AgentLookingForGroup*, byte> endRecruitment
        = (delegate* unmanaged<AgentLookingForGroup*, byte>)ISigScanner.Get().ScanText("40 53 48 83 EC 20 8B 81 ?? ?? ?? ?? 48 8B D9 80 A1 ?? ?? ?? ?? EF C1 E8 04 A8 01");

    extension(AgentLookingForGroup) {
        public static bool IsRecruiting => InfoModule.Instance()->IsOnlineStatusSet(26);
        public static void EndRecruitment() => endRecruitment(AgentLookingForGroup.Instance());
    }
}

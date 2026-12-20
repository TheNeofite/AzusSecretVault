using AzusSecretVault.Core;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Prevents the chat window from being moved.</summary>
internal sealed unsafe class DisableChatMovement : SimpleTweak
{
    private Hook<SetUiPositionDelegate>? _setUiPositionHook;
    private Hook<ChatPanelDragControlDelegate>? _chatPanelDragControlHook;

    public DisableChatMovement(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "ChatTweaks@DisableChatMovement";

    public override string Name => "Disable Chat Movement";

    public override string Description => "Prevents movement of the chat window.";

    protected override void OnEnable()
    {
        _setUiPositionHook = AddHook<SetUiPositionDelegate>(
            "40 53 48 83 EC 20 80 A2 ?? ?? ?? ?? ??",
            SetUiPositionDetour);

        _chatPanelDragControlHook = AddHook<ChatPanelDragControlDelegate>(
            "40 53 56 41 56 48 81 EC ?? ?? ?? ?? 48 8B F1",
            ChatPanelControlDetour);
    }

    protected override void OnDisable()
    {
    }

    private void ChatPanelControlDetour(AtkAddonControl* addonControl, ulong controlCode, ulong a3, nint a4, short* a5)
    {
        if (controlCode == 0x17)
            return;

        _chatPanelDragControlHook!.Original(addonControl, controlCode, a3, a4, a5);
    }

    private void* SetUiPositionDetour(AtkUnitManager* atkUnitManager, AtkUnitBase* unitBase, ulong a3)
    {
        if (unitBase->NameString.StartsWith("ChatLog", StringComparison.Ordinal))
            return null;

        return _setUiPositionHook!.Original(atkUnitManager, unitBase, a3);
    }

    private delegate void* SetUiPositionDelegate(AtkUnitManager* atkUnitManager, AtkUnitBase* unitBase, ulong a3);

    private delegate void ChatPanelDragControlDelegate(AtkAddonControl* addonControl, ulong controlCode, ulong a3, nint a4, short* a5);
}

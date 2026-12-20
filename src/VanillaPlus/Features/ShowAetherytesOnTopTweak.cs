using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using Dalamud.Game.Agent;
using Dalamud.Game.Agent.AgentArgTypes;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Newtonsoft.Json.Linq;
using System;
using AgentId = Dalamud.Game.Agent.AgentId;

namespace AzusSecretVault.VanillaPlus.Features;

/// <summary>Holds the map's control key down so aetherytes are drawn above other markers.</summary>
internal sealed class ShowAetherytesOnTopTweak : TweakDefinition
{
    private KeyStateFlags _controlPreState;

    public ShowAetherytesOnTopTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "ShowAetherytesOnTop";

    public override string Name => "Show aetherytes on top";

    public override string Description =>
        "Keeps the map's control key held so aetherytes are drawn above the other map markers.";

    protected override void OnEnable()
    {
        Track(Context.SubscribeAgentEvent(AgentEvent.PreUpdate, AgentId.Map, OnMapPreUpdate));
        Track(Context.SubscribeAgentEvent(AgentEvent.PostUpdate, AgentId.Map, OnMapPostUpdate));
    }

    protected override void OnDisable()
    {
        unsafe
        {
            // Restore the map's own key state in case the tweak is disabled mid-frame.
            AgentMap.Instance()->IsControlKeyPressed = true;
        }
    }

    private unsafe void OnMapPreUpdate(AgentEvent type, AgentArgs args)
    {
        if (AgentMap.Instance()->SelectedTerritoryId is 0)
            return;

        _controlPreState = ControlKeyState;
        ControlKeyState = KeyStateFlags.Down | KeyStateFlags.Held;
    }

    private unsafe void OnMapPostUpdate(AgentEvent type, AgentArgs args)
    {
        if (AgentMap.Instance()->SelectedTerritoryId is 0)
            return;

        if (!_controlPreState.HasFlag(KeyStateFlags.Down) && !_controlPreState.HasFlag(KeyStateFlags.Held))
        {
            ControlKeyState = KeyStateFlags.None;
            args.GetAgentPointer<AgentMap>()->IsControlKeyPressed = false;
        }
    }

    private static unsafe KeyStateFlags ControlKeyState
    {
        get => UIModule.Instance()->GetUIInputData()->KeyboardInputs.KeyState[(int)SeVirtualKey.CONTROL];
        set => UIModule.Instance()->GetUIInputData()->KeyboardInputs.KeyState[(int)SeVirtualKey.CONTROL] = value;
    }
}

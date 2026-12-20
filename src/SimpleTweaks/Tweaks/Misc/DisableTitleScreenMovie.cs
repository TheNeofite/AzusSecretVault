using AzusSecretVault.Core;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Prevents the title screen from starting the introduction movie after idling.</summary>
internal sealed unsafe class DisableTitleScreenMovie : SimpleTweak
{
    public DisableTitleScreenMovie(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "DisableTitleScreenMovie";

    public override string Name => "Disable Title Screen Movie";

    public override string Description => "Prevents the title screen from playing the introduction movie after 60 seconds.";

    protected override void OnEnable() => OnFramework(OnUpdate);

    protected override void OnDisable()
    {
    }

    private static void OnUpdate()
    {
        var lobby = AgentLobby.Instance();
        if (lobby is null)
            return;

        lobby->IdleTime = 0;
    }
}

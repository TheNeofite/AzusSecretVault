using AzusSecretVault.Core;
using AzusSecretVault.Tweaks;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using KamiToolKit.MapOverlay;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace AzusSecretVault.VanillaPlus.Features;

/// <summary>Adds markers for nearby non-party players to the map.</summary>
internal sealed unsafe class ShowPlayersOnMapTweak : TweakDefinition
{
    private const uint PlayerMarkerIcon = 60575;
    private const float MaximumDistance = 150f;

    private readonly List<(MapMarkerNode Node, int PlayerIndex)> _markers = [];
    private MapOverlayController? _overlay;

    public ShowPlayersOnMapTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "ShowPlayersOnMap";

    public override string Name => "Show players on map";

    public override string Description =>
        "Adds markers for nearby players to the map and colors friends differently.";

    protected override void OnEnable()
    {
        if (!KamiToolKitHost.IsReady)
        {
            Track(Context.SubscribeFrameworkUpdate(TryEnableOverlay));
            return;
        }

        EnableOverlay();
    }

    private void TryEnableOverlay()
    {
        if (_overlay is not null || !KamiToolKitHost.IsReady)
            return;

        EnableOverlay();
    }

    private void EnableOverlay()
    {
        _overlay = new MapOverlayController();
        _overlay.Enable();
        Track(_overlay);

        var count = CharacterManager.Instance()->BattleCharas.Length;
        for (var index = 0; index < count; index++)
        {
            var marker = new MapMarkerNode
            {
                IconId = PlayerMarkerIcon,
                Size = new Vector2(16f, 16f),
                IsVisible = false,
            };
            _overlay.AddMarker(marker);
            _markers.Add((marker, index));
        }

        Track(Context.SubscribeFrameworkUpdate(UpdateMarkers));
    }

    protected override void OnDisable() => _markers.Clear();

    private void UpdateMarkers()
    {
        var localCharacter = GameObjectManager.Instance()->Objects.IndexSorted[0].Value;
        var mapId = AgentMap.Instance()->CurrentMapId;

        foreach (var (marker, playerIndex) in _markers)
        {
            marker.IsVisible = false;
            if (localCharacter is null)
                continue;

            var battleCharacter = CharacterManager.Instance()->BattleCharas[playerIndex].Value;
            if (battleCharacter is null)
                continue;
            if (localCharacter == battleCharacter)
                continue;
            if (battleCharacter->ObjectKind is not ObjectKind.Pc)
                continue;
            if (battleCharacter->IsPartyMember)
                continue;
            if (!battleCharacter->GetIsTargetable())
                continue;
            if (Vector3.Distance(battleCharacter->Position, localCharacter->Position) > MaximumDistance)
                continue;

            marker.MultiplyColor = battleCharacter->IsFriend
                ? new Vector3(1f, 0.647f, 0f)
                : Vector3.One;
            marker.Position = new Vector2(battleCharacter->Position.X, battleCharacter->Position.Z);
            marker.TextTooltip = $"Lv. {battleCharacter->Level} {battleCharacter->NameString}";
            marker.MapId = mapId;
            marker.IsVisible = true;
        }
    }
}

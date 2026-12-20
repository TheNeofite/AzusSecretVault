using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Newtonsoft.Json.Linq;
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using GameVector3 = FFXIVClientStructs.FFXIV.Common.Math.Vector3;
using Vector3 = System.Numerics.Vector3;

namespace AzusSecretVault.XaSlave;

/// <summary>
/// Lets the player doze or sit anywhere by suppressing the position snap of the emote and
/// restoring the original position when standing up. Port of SoyaX/DozeAnywhere.
/// </summary>
internal sealed unsafe class XaDozeSitAnywhereTweak : XaTweak
{
    public const string FeatureId = "DozeSitAnywhere";

    private const string UseEmoteSignature = "E8 ?? ?? ?? ?? 40 84 ED 74 ?? 48 8B 4B ?? 48 8B 01 FF 90";
    private const string ShouldSnapSignature = "E8 ?? ?? ?? ?? 84 C0 0F 84 ?? ?? ?? ?? 4C 8D 74 24";
    private const string ShouldSnapUnsitSignature = "48 83 EC 38 F3 0F 10 05 ?? ?? ?? ?? 45 33 C9";

    private const ushort DozeEmoteId = 88;
    private const ushort SitEmoteId = 96;
    private const float UnsitRestoreDistance = 3f;

    private delegate byte ShouldSnapDelegate(Character* player, SnapPosition* snapPosition);

    private delegate* unmanaged<nint, ushort, nint, byte, byte, void> _useEmote;
    private Hook<ShouldSnapDelegate>? _shouldSnapHook;
    private Hook<ShouldSnapDelegate>? _shouldSnapUnsitHook;
    private Vector3? _savedSitPosition;
    private float? _savedSitRotation;
    private bool _suppressedSnap;

    public XaDozeSitAnywhereTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "Doze & Sit Anywhere";

    public override string Description =>
        "Uses the doze and sit emotes even without a bed or chair, and returns you to your original spot when standing up.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        if (ResolveFunction(UseEmoteSignature) is { } useEmoteAddress)
            _useEmote = (delegate* unmanaged<nint, ushort, nint, byte, byte, void>)useEmoteAddress;

        if (ResolveFunction(ShouldSnapSignature) is { } shouldSnapAddress)
            _shouldSnapHook = AddHook<ShouldSnapDelegate>(shouldSnapAddress, ShouldSnapDetour);

        if (ResolveFunction(ShouldSnapUnsitSignature) is { } shouldSnapUnsitAddress)
            _shouldSnapUnsitHook = AddHook<ShouldSnapDelegate>(shouldSnapUnsitAddress, ShouldSnapUnsitDetour);
    }

    protected override void OnDisable()
    {
        _useEmote = null;
        _savedSitPosition = null;
        _savedSitRotation = null;
        _suppressedSnap = false;
    }

    public override void DrawSettings()
    {
        var canEmote = _useEmote != null;

        if (ImGui.Button("Doze anywhere##dozeAnywhere"))
            Doze(suppressSnap: false);
        ImGui.SameLine();
        if (ImGui.Button("Sit anywhere##sitAnywhere"))
            Sit();

        ImGui.TextDisabled("Commands: /azu doze [nosnap], /azu sit");

        if (!canEmote)
            ImGui.TextDisabled("The emote function was not found in this game version.");
    }

    public override bool TryExecuteCommand(string verb, string arguments)
    {
        switch (verb.ToUpperInvariant())
        {
            case "DOZE":
                Doze(arguments.Contains("nosnap", StringComparison.OrdinalIgnoreCase));
                return true;
            case "SIT":
                Sit();
                return true;
            default:
                return false;
        }
    }

    private void Doze(bool suppressSnap)
    {
        if (_useEmote == null)
            return;

        var agent = AgentModule.Instance()->GetAgentByInternalId(AgentId.Emote);
        if (agent == null)
            return;

        _suppressedSnap = suppressSnap;
        try
        {
            _useEmote((nint)agent, DozeEmoteId, nint.Zero, 0, 0);
        }
        finally
        {
            _suppressedSnap = false;
        }
    }

    private void Sit()
    {
        if (_useEmote == null)
            return;

        var player = (Character*)(Context.ObjectTable.LocalPlayer?.Address ?? nint.Zero);
        if (player == null)
            return;

        var agent = AgentModule.Instance()->GetAgentByInternalId(AgentId.Emote);
        if (agent == null)
            return;

        _savedSitPosition = new Vector3(player->GameObject.Position.X, player->GameObject.Position.Y, player->GameObject.Position.Z);
        _savedSitRotation = player->GameObject.Rotation;
        _useEmote((nint)agent, SitEmoteId, nint.Zero, 0, 0);
    }

    private byte ShouldSnapDetour(Character* player, SnapPosition* snapPosition)
    {
        if (_suppressedSnap)
            return 0;

        return _shouldSnapHook?.Original(player, snapPosition) ?? 0;
    }

    private byte ShouldSnapUnsitDetour(Character* player, SnapPosition* snapPosition)
    {
        var original = _shouldSnapUnsitHook?.Original(player, snapPosition) ?? 0;
        if (original == 0)
            return 0;

        if (_savedSitPosition is { } position && _savedSitRotation is { } rotation
            && player != null && snapPosition != null
            && Distance(player->GameObject.Position, position) < UnsitRestoreDistance)
        {
            snapPosition->PositionB.X = position.X;
            snapPosition->PositionB.Y = position.Y;
            snapPosition->PositionB.Z = position.Z;
            snapPosition->RotationB = rotation;
        }

        _savedSitPosition = null;
        _savedSitRotation = null;
        return original;
    }

    private static float Distance(GameVector3 a, Vector3 b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        var dz = a.Z - b.Z;
        return MathF.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

#pragma warning disable CS0649 // Fields are part of the native layout and are never read by managed code.
    [StructLayout(LayoutKind.Explicit, Size = 0x38)]
    private struct SnapPosition
    {
        [FieldOffset(0x00)] public GameVector3 PositionA;
        [FieldOffset(0x10)] public float RotationA;
        [FieldOffset(0x20)] public GameVector3 PositionB;
        [FieldOffset(0x30)] public float RotationB;
    }
#pragma warning restore CS0649
}

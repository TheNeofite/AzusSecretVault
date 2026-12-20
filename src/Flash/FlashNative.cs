using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace AzusSecretVault.Flash;

/// <summary>Reads native emote/animation state to detect when an emote has finished.</summary>
internal static unsafe class FlashNative
{
    /// <summary>True while the character is playing or looping an emote animation.</summary>
    public static bool IsEmoting(nint characterAddress)
    {
        if (characterAddress == nint.Zero)
            return false;

        var character = (Character*)characterAddress;
        return character->EmoteController.IsEmoting() || character->EmoteController.IsInEmoteLoop();
    }
}

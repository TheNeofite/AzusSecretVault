using Dalamud.Game.Text;
using Dalamud.Plugin.Services;
using System;

namespace AzusSecretVault.Flash;

/// <summary>
/// Detects emotes of other characters through the chat log. The local player is handled by
/// the native emote hook instead; this path only matters for entries that are not restricted
/// to the local player and requires the client's "Log Emotes" setting.
/// </summary>
internal sealed class FlashEmoteWatcher : IDisposable
{
    public event Action<string, string>? EmoteMessageSeen;

    private readonly IChatGui _chatGui;
    private readonly IPluginLog _log;
    private readonly IChatGui.OnHandleableChatMessageDelegate _handler;
    private bool _disposed;

    public FlashEmoteWatcher(IChatGui chatGui, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(chatGui);
        ArgumentNullException.ThrowIfNull(log);

        _chatGui = chatGui;
        _log = log;

        _handler = message =>
        {
            if (message.LogKind != XivChatType.StandardEmote && message.LogKind != XivChatType.CustomEmote)
                return;

            try
            {
                EmoteMessageSeen?.Invoke(message.Sender?.TextValue ?? string.Empty, message.Message.TextValue);
            }
#pragma warning disable CA1031 // A chat-parsing error must not break the chat log.
            catch (Exception ex)
            {
                _log.Error(ex, "Flash: error while handling an emote chat message.");
            }
#pragma warning restore CA1031
        };

        _chatGui.ChatMessage += _handler;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _chatGui.ChatMessage -= _handler;
        EmoteMessageSeen = null;
    }
}

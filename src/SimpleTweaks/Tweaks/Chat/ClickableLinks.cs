using AzusSecretVault.Core;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Turns URLs posted in chat into clickable links.</summary>
internal sealed class ClickableLinks : SimpleTweak
{
    private const uint LinkHandlerId = 0x53547001;

    private static readonly Regex UrlRegex = new(
        @"(http|ftp|https)://([\w_-]+(?:(?:\.[\w_-]+)+))([\w.,@?^=%&:/~+#-]*[\w@?^=%&/~+#-])?",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private DalamudLinkPayload? _urlLinkPayload;

    public ClickableLinks(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "ChatTweaks@ClickableLinks";

    public override string Name => "Clickable Links in Chat";

    public override string Description => "Parses links posted in chat and allows them to be clicked.";

    protected override void OnEnable()
    {
        _urlLinkPayload = Context.ChatGui.AddChatLinkHandler(LinkHandlerId, UrlLinkHandle);
        OnChatMessage(OnChatMessageReceived);
    }

    protected override void OnDisable()
    {
        if (_urlLinkPayload is null)
            return;

        Context.ChatGui.RemoveChatLinkHandler(LinkHandlerId);
        _urlLinkPayload = null;
    }

    private static void UrlLinkHandle(uint id, SeString message)
    {
        var url = message.TextValue.Replace("\u00A0", string.Empty, StringComparison.Ordinal);
        using var process = Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
    }

    private static bool IsBattleType(XivChatType type)
    {
        var channel = (int)type & 0x7F;
        return channel is 41 or 42 or 43 or 44 or 45 or 46 or 47 or 48 or 49 or 58;
    }

    private void OnChatMessageReceived(IHandleableChatMessage message)
    {
        if (IsBattleType(message.LogKind) || _urlLinkPayload is null)
            return;

        var isModified = false;
        var payloads = new List<Payload>();
        var linkDepth = 0;

        foreach (var payload in message.Message.Payloads)
        {
            if (payload is DalamudLinkPayload)
            {
                linkDepth++;
            }
            else if (linkDepth > 0 && payload is RawPayload raw && RawPayload.LinkTerminator.Equals(raw))
            {
                linkDepth--;
            }

            if (linkDepth == 0 && payload is TextPayload textPayload)
            {
                var text = textPayload.Text ?? string.Empty;
                var match = UrlRegex.Match(text);
                if (match.Success)
                {
                    var index = 0;
                    do
                    {
                        if (match.Index > index)
                        {
                            payloads.Add(new TextPayload(text.Substring(index, match.Index - index)));
                            index = match.Index;
                        }

                        payloads.Add(_urlLinkPayload);
                        payloads.Add(new TextPayload(match.Value));
                        payloads.Add(RawPayload.LinkTerminator);
                        index += match.Value.Length;
                        match = match.NextMatch();
                    }
                    while (match.Success);

                    if (index < text.Length)
                        payloads.Add(new TextPayload(text[index..]));

                    isModified = true;
                }
                else
                {
                    payloads.Add(payload);
                }
            }
            else
            {
                payloads.Add(payload);
            }
        }

        if (!isModified)
            return;

        message.Message.Payloads.Clear();
        message.Message.Payloads.AddRange(payloads);
    }
}

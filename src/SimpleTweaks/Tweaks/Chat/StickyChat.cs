using AzusSecretVault.Core;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Shell;
using FFXIVClientStructs.FFXIV.Component.Shell;
using Newtonsoft.Json.Linq;
using System;
using System.Text.RegularExpressions;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Keeps the chat channel after a temporary chat message such as <c>/p hello</c>.</summary>
internal sealed unsafe class StickyChat : SimpleTweak
{
    private static readonly Regex CrossWorldLinkshellShort =
        new(@"^\/cwl[1-8] .+", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private static readonly Regex CrossWorldLinkshellLong =
        new(@"^\/cwlinkshell[1-8] .+", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private static readonly Regex LinkshellShort =
        new(@"^\/l[1-8] .+", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private static readonly Regex LinkshellLong =
        new(@"^\/linkshell[1-8] .+", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private Hook<ShellCommandModule.Delegates.ExecuteCommandInner>? _hook;

    public StickyChat(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "ChatTweaks@StickyChat";

    public override string Name => "Sticky Chat";

    public override string Description =>
        "Sets the chat channel when you use temporary chat messages. Example: \"/p hello!\" sets the channel to Party.";

    protected override void OnEnable()
    {
        _hook = AddHook<ShellCommandModule.Delegates.ExecuteCommandInner>(
            ShellCommandModule.Addresses.ExecuteCommandInner.Value,
            OnExecuteCommand);
    }

    protected override void OnDisable()
    {
    }

    private void OnExecuteCommand(ShellCommandModule* commandModule, Utf8String* command, UIModule* uiModule)
    {
        try
        {
            ApplyChatType(command->ToString());
        }
#pragma warning disable CA1031 // A chat helper must never block the original command.
        catch (Exception ex)
        {
            Context.PluginLog.Error(ex, "Simple Tweaks: sticky chat failed.");
        }
#pragma warning restore CA1031

        _hook!.Original(commandModule, command, uiModule);
    }

    private static void ApplyChatType(string input)
    {
        var shellModule = RaptureShellModule.Instance();
        if (shellModule is null)
            return;

        switch (input)
        {
            case not null when input.StartsWith("/party ", StringComparison.Ordinal):
            case not null when input.StartsWith("/p ", StringComparison.Ordinal):
                SetChannel(shellModule, 2, "/party");
                break;
            case not null when input.StartsWith("/say ", StringComparison.Ordinal):
            case not null when input.StartsWith("/s ", StringComparison.Ordinal):
                SetChannel(shellModule, 1, "/say");
                break;
            case not null when input.StartsWith("/alliance ", StringComparison.Ordinal):
            case not null when input.StartsWith("/a ", StringComparison.Ordinal):
                SetChannel(shellModule, 3, "/alliance");
                break;
            case not null when input.StartsWith("/freecompany ", StringComparison.Ordinal):
            case not null when input.StartsWith("/fc ", StringComparison.Ordinal):
                SetChannel(shellModule, 6, "/freecompany");
                break;
            case not null when input.StartsWith("/novice ", StringComparison.Ordinal):
            case not null when input.StartsWith("/beginner ", StringComparison.Ordinal):
            case not null when input.StartsWith("/n ", StringComparison.Ordinal):
                SetChannel(shellModule, 8, "/novice");
                break;
            case not null when input.StartsWith("/yell ", StringComparison.Ordinal):
            case not null when input.StartsWith("/y ", StringComparison.Ordinal):
                SetChannel(shellModule, 4, "/yell");
                break;
            case not null when CrossWorldLinkshellLong.IsMatch(input) && input.Length > 12:
                if (int.TryParse(input[12..13], out var crossWorldLong))
                    SetChannel(shellModule, crossWorldLong + 8, $"/cwl{crossWorldLong}");
                break;
            case not null when CrossWorldLinkshellShort.IsMatch(input) && input.Length > 4:
                if (int.TryParse(input[4..5], out var crossWorldShort))
                    SetChannel(shellModule, crossWorldShort + 8, $"/cwl{crossWorldShort}");
                break;
            case not null when LinkshellLong.IsMatch(input) && input.Length > 10:
                if (int.TryParse(input[10..11], out var linkshellLong))
                    SetChannel(shellModule, linkshellLong + 18, $"/linkshell{linkshellLong}");
                break;
            case not null when LinkshellShort.IsMatch(input) && input.Length > 2:
                if (int.TryParse(input[2..3], out var linkshellShort))
                    SetChannel(shellModule, linkshellShort + 18, $"/linkshell{linkshellShort}");
                break;
        }
    }

    private static void SetChannel(RaptureShellModule* shellModule, int chatType, string channel)
    {
        shellModule->ChatType = chatType;
        shellModule->CurrentChannel.SetString(channel);
    }
}

using AzusSecretVault.Core;
using AzusSecretVault.UI;
using Dalamud.Bindings.ImGui;
using Newtonsoft.Json.Linq;
using System;

namespace AzusSecretVault.XaSlave;

/// <summary>
/// Releases an AutoRetainer suppression left behind by a plugin reload or update and clears
/// the stale task state with <c>/ays reset</c>. Port of XA Slave's AR startup recovery.
/// </summary>
internal sealed class XaArStartupRecoveryTweak : XaTweak
{
    public const string FeatureId = "ArStartupRecovery";

    private XaAutoRetainerIpc? _ipc;
    private long _nextCheck;
    private bool _resetPending;
    private bool _completed;

    public XaArStartupRecoveryTweak(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => FeatureId;

    public override string Name => "AutoRetainer Startup Recovery";

    public override string Description =>
        "Releases an AutoRetainer suppression left behind by a reload and resets its task state once.";

    protected override void OnEnable()
    {
        _ipc = new XaAutoRetainerIpc(Context);
        _nextCheck = 0;
        _resetPending = false;
        _completed = false;
        OnFramework(Check);
    }

    protected override void OnDisable()
    {
        _ipc = null;
        _resetPending = false;
    }

    private void Check()
    {
        if (_completed || _ipc is null || Environment.TickCount64 < _nextCheck)
            return;

        _nextCheck = Environment.TickCount64 + 1000;

        if (_resetPending)
        {
            if (!Context.IsLoggedIn)
                return;

            SendCommand("/ays reset");
            _completed = true;
            _resetPending = false;
            Context.PluginLog.Information($"{Id}: sent /ays reset after releasing the AutoRetainer suppression.");
            return;
        }

        if (!_ipc.IsAvailable)
            return;

        if (_ipc.GetSuppressed() is not true)
        {
            _completed = true;
            return;
        }

        Context.PluginLog.Warning($"{Id}: AutoRetainer was suppressed on plugin load; performing the one-time recovery.");
        _ipc.SetSuppressed(false);
        if (Context.IsLoggedIn)
        {
            SendCommand("/ays reset");
            _completed = true;
        }
        else
        {
            _resetPending = true;
        }
    }

    private static unsafe void SendCommand(string command)
    {
        var uiModule = FFXIVClientStructs.FFXIV.Client.UI.UIModule.Instance();
        if (uiModule is null)
            return;

        using var text = new FFXIVClientStructs.FFXIV.Client.System.String.Utf8String(command);
        uiModule->ProcessChatBoxEntry(&text, nint.Zero, false);
    }
}

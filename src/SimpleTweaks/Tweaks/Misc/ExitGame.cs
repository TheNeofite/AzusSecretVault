using AzusSecretVault.Core;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using Newtonsoft.Json.Linq;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Closes the game safely when Alt + F4 is pressed.</summary>
internal sealed unsafe class ExitGame : SimpleTweak
{
    private const int WmClose = 0x10;

    public ExitGame(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "ExitGame";

    public override string Name => "Alt + F4 Exit Game";

    public override string Description => "Pressing Alt + F4 causes the game to close safely.";

    protected override void OnEnable() => OnFramework(OnUpdate);

    protected override void OnDisable()
    {
    }

    private static void OnUpdate()
    {
        var input = UIInputData.Instance();
        if (input is null)
            return;

        if (!input->IsKeyDown(SeVirtualKey.MENU) || !input->IsKeyPressed(SeVirtualKey.F4))
            return;

        using var process = Process.GetCurrentProcess();
        SendMessage(process.MainWindowHandle, WmClose, 0, 0);
    }

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SendMessage(nint hWnd, int wMsg, nint wParam, nint lParam);
}

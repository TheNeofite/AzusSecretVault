using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System;
using System.Numerics;

namespace AzusSecretVault.Bdth;

/// <summary>
/// The original BDTHPlugin floating windows: the small main controls window, the furnishing
/// list and the debug window.
/// </summary>
internal sealed class BdthWindows
{
    private readonly WindowSystem _windows = new("AzusSecretVaultBDTH");
    private readonly BdthMainWindow _main;
    private readonly BdthFurnishingListWindow _furnishingList;
    private readonly BdthDebugWindow _debug;

    public BdthWindows(BdthUi ui)
    {
        ArgumentNullException.ThrowIfNull(ui);

        _main = new BdthMainWindow(ui);
        _furnishingList = new BdthFurnishingListWindow(ui);
        _debug = new BdthDebugWindow(ui);
        _windows.AddWindow(_main);
        _windows.AddWindow(_furnishingList);
        _windows.AddWindow(_debug);
    }

    public bool MainOpen
    {
        get => _main.IsOpen;
        set => _main.IsOpen = value;
    }

    public bool FurnishingListOpen
    {
        get => _furnishingList.IsOpen;
        set => _furnishingList.IsOpen = value;
    }

    public bool DebugOpen
    {
        get => _debug.IsOpen;
        set => _debug.IsOpen = value;
    }

    public void RequestResetMainWindow() => _main.RequestReset();

    public void Draw() => _windows.Draw();

    private sealed class BdthMainWindow : Window
    {
        private readonly BdthUi _owner;
        private bool _resetRequested;

        public BdthMainWindow(BdthUi owner)
            : base(
                "Burning Down the House##AzusSecretVaultBdthMain",
                ImGuiWindowFlags.NoScrollbar
                | ImGuiWindowFlags.NoScrollWithMouse
                | ImGuiWindowFlags.NoResize
                | ImGuiWindowFlags.AlwaysAutoResize)
        {
            _owner = owner;
        }

        public void RequestReset() => _resetRequested = true;

        public override void PreDraw()
        {
            if (!_resetRequested)
                return;

            _resetRequested = false;
            ImGui.SetNextWindowPos(new Vector2(69f, 69f), ImGuiCond.Always);
        }

        public override void Draw() => _owner.DrawMainWindowContents();
    }

    private sealed class BdthFurnishingListWindow : Window
    {
        private readonly BdthUi _owner;

        public BdthFurnishingListWindow(BdthUi owner)
            : base("Furnishing List##AzusSecretVaultBdthList")
        {
            _owner = owner;
        }

        public override void PreDraw()
        {
            // Only allow the furnishing list while the housing menu is open indoors.
            IsOpen &= _owner.CanShowFurnishingListWindow();
        }

        public override void Draw()
        {
            var fontScale = ImGui.GetIO().FontGlobalScale;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(120f * fontScale, 100f * fontScale),
                MaximumSize = new Vector2(400f * fontScale, 1000f * fontScale),
            };

            _owner.DrawFurnishingListWindowContents();
        }
    }

    private sealed class BdthDebugWindow : Window
    {
        private readonly BdthUi _owner;

        public BdthDebugWindow(BdthUi owner)
            : base("BDTH Debug##AzusSecretVaultBdthDebug")
        {
            _owner = owner;
        }

        public override void Draw() => _owner.DrawDebugWindowContents();
    }
}

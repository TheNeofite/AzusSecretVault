using Dalamud.Game.NativeWrapper;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Common.Math;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Runtime.InteropServices;

namespace AzusSecretVault.EnhancedContextMenu;

internal readonly record struct MenuAnchor(float X, float Y, float Right, float Bottom);

/// <summary>Reads and closes the game context menu add-on.</summary>
internal static unsafe class NativeContextMenu
{
    private static readonly uint ProcessId = (uint)Environment.ProcessId;

    public static bool GameIsForeground()
    {
        var threadId = GetWindowThreadProcessId(GetForegroundWindow(), out var processId);
        return threadId != 0 && processId == ProcessId;
    }

    public static bool IsOpen()
    {
        var addon = Find("ContextMenu");
        return !addon.IsNull && addon.IsVisible;
    }

    public static bool TryGetAnchor(out MenuAnchor anchor)
    {
        anchor = default;
        var addon = Find("ContextMenu");
        if (addon.IsNull || !addon.IsVisible)
            return false;

        float x = addon.X;
        float y = addon.Y;
        var right = x + addon.ScaledWidth;
        var bottom = y + addon.ScaledHeight;
        var unit = (AtkUnitBase*)addon.Address;
        var bounds = new Bounds();
        unit->GetWindowBounds(&bounds);
        if (bounds.Width > 0 && bounds.Height > 0)
        {
            x = bounds.Pos1.X;
            y = bounds.Pos1.Y;
            right = bounds.Pos2.X;
            bottom = bounds.Pos2.Y;
        }

        anchor = new MenuAnchor(x, y, right, bottom);
        return true;
    }

    public static bool ParentStillThere(nint parent, ushort parentId)
    {
        if (parent == 0)
            return true;

        var manager = RaptureAtkUnitManager.Instance();
        return manager != null && (nint)manager->GetAddonById(parentId) == parent;
    }

    public static void Close()
    {
        CloseOne("AddonContextSub");
        CloseOne("ContextMenu");
    }

    private static void CloseOne(string name)
    {
        var addon = Find(name);
        if (!addon.IsNull && addon.IsVisible)
            ((AtkUnitBase*)addon.Address)->FireCallbackInt(-2);
    }

    private static AtkUnitBasePtr Find(string name) => Plugin.GameGui.GetAddonByName(name, 1);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}

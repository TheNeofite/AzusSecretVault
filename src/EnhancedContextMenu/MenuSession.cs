using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin;
using System.Collections.Generic;

namespace AzusSecretVault.EnhancedContextMenu;

/// <summary>One level of the overlay panel: title, entries and the selected row.</summary>
internal readonly record struct PanelLevel(
    string Title,
    IMenuItem[] Items,
    bool Nested,
    bool Focused,
    int Selected);

/// <summary>Plugin entries taken from one open of the game context menu.</summary>
internal sealed class MenuSession
{
    public const int MaxDepth = 32;

    private readonly Stack<MenuLevel> _levels = new();

    public MenuSession(IMenuArgs args, MenuTargetWatch watch)
    {
        Args = args;
        Watch = watch;
    }

    public IMenuArgs Args { get; }

    public MenuTargetWatch Watch { get; }

    public IExposedPlugin[] LoadedPlugins { get; set; } = [];

    public int Depth => _levels.Count;

    public MenuLevel Current => _levels.Peek();

    public bool StillValid() =>
        Watch.Unchanged() && NativeContextMenu.ParentStillThere(Watch.Parent, Watch.ParentId);

    public bool PluginsStillLoaded()
    {
        foreach (var plugin in LoadedPlugins)
        {
            if (!plugin.IsLoaded)
                return false;
        }

        return true;
    }

    public void Push(string title, IMenuItem[] items)
    {
        var level = new MenuLevel(title, items);
        level.Selected = _levels.Count > 0 ? MenuLevel.BackRow : FirstEnabled(items);
        _levels.Push(level);
    }

    public void Pop()
    {
        if (_levels.Count > 1)
            _levels.Pop();
    }

    private static int FirstEnabled(IMenuItem[] items)
    {
        for (var i = 0; i < items.Length; i++)
        {
            if (MenuLevel.CanRun(items[i]))
                return i;
        }

        return 0;
    }
}

/// <summary>Rows of one overlay level.</summary>
internal sealed class MenuLevel
{
    public const int BackRow = -1;

    public MenuLevel(string title, IMenuItem[] items)
    {
        Title = title;
        Items = items;
    }

    public string Title { get; }

    public IMenuItem[] Items { get; }

    public int Selected { get; set; }

    public static bool CanRun(IMenuItem item) => item.IsEnabled && item.OnClicked != null;
}

/// <summary>Click arguments passed back to the plugin that registered the entry.</summary>
internal sealed class ClickArgs : IMenuItemClickedArgs
{
    private static readonly IReadOnlySet<nint> EmptyInterfaces = new HashSet<nint>();

    private readonly IMenuArgs _source;
    private readonly SeString _fallbackName;
    private readonly Action<SeString?, IReadOnlyList<IMenuItem>> _openSubmenu;

    public ClickArgs(IMenuArgs source, SeString fallbackName, Action<SeString?, IReadOnlyList<IMenuItem>> openSubmenu)
    {
        _source = source;
        _fallbackName = fallbackName;
        _openSubmenu = openSubmenu;
    }

    public bool Active { get; set; } = true;

    public IReadOnlySet<nint> EventInterfaces => _source.EventInterfaces ?? EmptyInterfaces;

    public string AddonName => _source.AddonName ?? "";

    public nint AddonPtr => _source.AddonPtr;

    public nint AgentPtr => _source.AgentPtr;

    public ContextMenuType MenuType => _source.MenuType;

    public MenuTarget Target => _source.Target;

    public void OpenSubmenu(SeString name, IReadOnlyList<IMenuItem> items) =>
        TryOpen(name ?? _fallbackName, items);

    public void OpenSubmenu(IReadOnlyList<IMenuItem> items) =>
        TryOpen(_fallbackName, items);

    private void TryOpen(SeString name, IReadOnlyList<IMenuItem>? items)
    {
        if (!Active || items == null || items.Count == 0)
            return;

        _openSubmenu(name, items);
    }
}

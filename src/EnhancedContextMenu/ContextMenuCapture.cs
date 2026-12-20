using AzusSecretVault.Core;
using AzusSecretVault.Modules;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AzusSecretVault.EnhancedContextMenu;

/// <summary>
/// Takes Dalamud context entries off the game menu while it is being built.
/// SelectedItems is cleared so those entries are not copied onto the menu.
/// The game's value buffer is only read. Entries that cannot be moved are put back.
/// </summary>
internal sealed unsafe class ContextMenuCapture : IDisposable
{
    private delegate ushort OpenDelegate(
        AtkModule* module,
        byte* name,
        int count,
        AtkValue* values,
        AgentInterface* agent,
        nint a7,
        bool a8);

    private readonly EnhancedContextMenuModule _module;
    private readonly ModuleContext _context;
    private readonly EnhancedContextMenuSettings _settings;
    private readonly IContextMenu _parent;
    private readonly FieldInfo _selectedItems;
    private readonly FieldInfo _submenuItems;
    private readonly Action<SeString, IReadOnlyList<IMenuItem>, int, int> _openNative;
    private readonly HashSet<string> _nativeOnly = [];
    private readonly Hook<OpenDelegate> _hook;
    private int _depth;
    private bool _observed;
    private bool _passingNative;
    private bool _disposed;

    public ContextMenuCapture(
        EnhancedContextMenuModule module,
        ModuleContext context,
        EnhancedContextMenuSettings settings)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);

        _module = module;
        _context = context;
        _settings = settings;
        _parent = ResolveParent(context.ContextMenu);
        _selectedItems = Require(_parent.GetType(), "<SelectedItems>k__BackingField");
        _submenuItems = Require(_parent.GetType(), "<SubmenuItems>k__BackingField");
        if (_selectedItems.FieldType != typeof(List<IMenuItem>))
            throw new NotSupportedException("Dalamud SelectedItems layout does not match this build.");

        var openNative = _parent.GetType().GetMethod(
            "OpenSubmenu",
            BindingFlags.Instance | BindingFlags.NonPublic,
            [typeof(SeString), typeof(IReadOnlyList<IMenuItem>), typeof(int), typeof(int)]);
        if (openNative == null)
            throw new NotSupportedException("Native submenu fallback is unavailable.");

        _openNative = openNative.CreateDelegate<Action<SeString, IReadOnlyList<IMenuItem>, int, int>>(_parent);

        var table = RaptureAtkModule.StaticVirtualTablePointer;
        if (table == null)
            throw new NotSupportedException("RaptureAtkModule vtable is unavailable.");

        var address = ((nint*)table)[22];
        if (address == 0)
            throw new NotSupportedException("Context menu open address is empty.");

        _hook = context.GameInteropProvider.HookFromAddress<OpenDelegate>(address, Open);
        try
        {
            _hook.Enable();
        }
        catch
        {
            _hook.Dispose();
            throw;
        }
    }

    public bool CanMoveAll(IReadOnlyList<IMenuItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        foreach (var item in items)
        {
            if (!CanMove(item))
                return false;
        }

        return true;
    }

    public void ReturnToGame(SeString title, IReadOnlyList<IMenuItem> items, IMenuItem? parent)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(items);

        RememberNative(parent);
        var addon = _context.GameGui.GetAddonByName("ContextMenu", 1);
        var x = addon.IsNull ? 0 : (int)addon.X;
        var y = addon.IsNull ? 0 : (int)addon.Y;
        _module.CloseSession();
        _passingNative = true;
        try
        {
            _openNative(title, items, x, y);
        }
        finally
        {
            _passingNative = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _hook.Dispose();
    }

    private ushort Open(
        AtkModule* module,
        byte* name,
        int count,
        AtkValue* values,
        AgentInterface* agent,
        nint a7,
        bool a8)
    {
        var addonName = name == null
            ? ReadOnlySpan<byte>.Empty
            : MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name);
        var isRoot = addonName.SequenceEqual("ContextMenu"u8);
        var isSub = addonName.SequenceEqual("AddonContextSub"u8);

        if (isSub && _module.ShouldCapture)
        {
            _module.CloseSession();
            if (!_passingNative)
                _submenuItems.SetValue(_parent, null);
        }

        if (!isRoot || !_module.ShouldCapture || _depth > 0)
            return _hook.Original(module, name, count, values, agent, a7, a8);

        _module.CloseSession();

        _depth++;
        _observed = false;
        var expectEvent = IsSupportedAgent(agent);
        _parent.OnMenuOpened += Capture;
        try
        {
            var result = _hook.Original(module, name, count, values, agent, a7, a8);
            if (expectEvent && !_observed)
            {
                _module.Fail(new InvalidOperationException(
                    "Context menu capture did not run. Hook order does not match this Dalamud build."));
            }

            return result;
        }
#pragma warning disable CA1031 // A broken capture hook must never escape into the game's UI thread.
        catch (Exception ex)
        {
            _module.Fail(ex);
            return 0;
        }
#pragma warning restore CA1031
        finally
        {
            _parent.OnMenuOpened -= Capture;
            _depth--;
        }
    }

    private void Capture(IMenuOpenedArgs args)
    {
        _observed = true;
        if (_passingNative)
            return;

        if (_selectedItems.GetValue(_parent) is not List<IMenuItem> items || items.Count == 0)
        {
            _module.CloseSession();
            return;
        }

        var all = items.ToArray();
        var visible = _settings.SelectVisible(args.MenuType, all);
        // Hidden entries stay on the game's own menu; only visible ones move to the overlay.
        var hidden = all.Where(item => !visible.Any(candidate => ReferenceEquals(candidate, item))).ToArray();
        items.Clear();
        items.AddRange(hidden);
        if (visible.Length == 0)
        {
            _context.PluginLog.Information("Every plugin entry on the last menu is hidden.");
            _module.CloseSession();
            return;
        }

        string? stayed = null;
        if (!MenuTargetWatch.TryCreate(args, out var watch))
            stayed = "The last menu stayed on the game menu. Its target could not be tracked.";
        else if (!CanMoveAll(visible))
            stayed = "The last menu stayed on the game menu. An entry could not be moved.";

        if (stayed != null)
        {
            items.AddRange(visible);
            _context.PluginLog.Information(stayed);
            _module.CloseSession();
            return;
        }

        _module.BeginSession(args, visible, watch);
    }

    private bool CanMove(IMenuItem item)
    {
        if (!item.IsEnabled || item.OnClicked == null)
            return true;

        try
        {
            foreach (var callback in item.OnClicked.GetInvocationList())
            {
                if (callback.Method.IsDefined(typeof(AsyncStateMachineAttribute), false))
                    return false;

                if (_nativeOnly.Contains(MenuEntryKey.MethodId(callback.Method)))
                    return false;
            }

            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    private void RememberNative(IMenuItem? parent)
    {
        if (parent?.OnClicked == null)
            return;

        try
        {
            foreach (var callback in parent.OnClicked.GetInvocationList())
                _nativeOnly.Add(MenuEntryKey.MethodId(callback.Method));
        }
        catch (InvalidOperationException)
        {
        }
        catch (NotSupportedException)
        {
        }
    }

    private static bool IsSupportedAgent(AgentInterface* agent)
    {
        if (agent == null)
            return false;

        return agent == (AgentInterface*)AgentInventoryContext.Instance()
            || agent == (AgentInterface*)AgentContext.Instance();
    }

    private static IContextMenu ResolveParent(IContextMenu scoped)
    {
        var parentField = scoped.GetType().GetField("parentService", BindingFlags.Instance | BindingFlags.NonPublic);
        if (parentField?.GetValue(scoped) is IContextMenu parent)
            return parent;

        return scoped;
    }

    private static FieldInfo Require(Type type, string name) =>
        type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new NotSupportedException($"Dalamud ContextMenu field '{name}' was not found.");
}

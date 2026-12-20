using AzusSecretVault.Core;
using Dalamud.Plugin.Ipc;
using System;
using System.Linq;

namespace AzusSecretVault.XaSlave;

/// <summary>Optional AutoRetainer IPC used by the two XA AutoRetainer helpers.</summary>
internal sealed class XaAutoRetainerIpc
{
    private readonly ModuleContext _context;
    private readonly ICallGateSubscriber<bool>? _getSuppressed;
    private readonly ICallGateSubscriber<bool, object>? _setSuppressed;
    private readonly ICallGateSubscriber<bool>? _getMultiMode;
    private readonly ICallGateSubscriber<bool, object>? _setMultiMode;

    public XaAutoRetainerIpc(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        var ipc = context.PluginInterface;
        _getSuppressed = ipc.GetIpcSubscriber<bool>("AutoRetainer.GetSuppressed");
        _setSuppressed = ipc.GetIpcSubscriber<bool, object>("AutoRetainer.SetSuppressed");
        _getMultiMode = ipc.GetIpcSubscriber<bool>("AutoRetainer.GetMultiModeEnabled");
        _setMultiMode = ipc.GetIpcSubscriber<bool, object>("AutoRetainer.SetMultiModeEnabled");
    }

    public bool IsAvailable
        => _context.PluginInterface.InstalledPlugins.Any(plugin =>
            plugin.IsLoaded && string.Equals(plugin.InternalName, "AutoRetainer", StringComparison.Ordinal));

    public bool? GetSuppressed()
    {
        if (!IsAvailable)
            return null;

        try
        {
            return _getSuppressed?.InvokeFunc();
        }
#pragma warning disable CA1031 // An absent IPC provider must not break the helper.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    public bool SetSuppressed(bool suppressed)
    {
        if (!IsAvailable)
            return false;

        try
        {
            _setSuppressed?.InvokeAction(suppressed);
            return true;
        }
#pragma warning disable CA1031 // An absent IPC provider must not break the helper.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }

    public bool GetMultiModeEnabled()
    {
        if (!IsAvailable)
            return false;

        try
        {
            return _getMultiMode?.InvokeFunc() ?? false;
        }
#pragma warning disable CA1031 // An absent IPC provider must not break the helper.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }

    public bool SetMultiModeEnabled(bool enabled)
    {
        if (!IsAvailable)
            return false;

        try
        {
            _setMultiMode?.InvokeAction(enabled);
            return true;
        }
#pragma warning disable CA1031 // An absent IPC provider must not break the helper.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }
}

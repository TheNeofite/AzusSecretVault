using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using KamiToolKit;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace AzusSecretVault.Core;

/// <summary>
/// Owns the process-wide KamiToolKit library lifecycle for every Vault module. Modules that
/// use KamiToolKit controllers wait for <see cref="IsReady"/> instead of initializing the
/// library themselves, so the start order of the modules does not matter.
/// </summary>
internal static class KamiToolKitHost
{
    private static Task? _initTask;
    private static volatile bool _ready;

    public static bool IsReady => _ready;

    public static string? StartupError { get; private set; }

    public static void Initialize(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(log);

        if (_initTask is not null)
            return;

        StartupError = null;
        _initTask = KamiToolKitLibrary.InitializeAsync(pluginInterface, "AzusSecretVault");
        _ = _initTask.ContinueWith(
            task =>
            {
                if (task.IsCompletedSuccessfully)
                {
                    _ready = true;
                    return;
                }

                var error = task.Exception?.GetBaseException()
                    ?? new InvalidOperationException("KamiToolKit initialization was cancelled.");
                StartupError = $"KamiToolKit could not be initialized: {error.Message}";
                log.Error(error, "KamiToolKit could not be initialized.");
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public static void Dispose()
    {
        var initTask = _initTask;
        _initTask = null;
        if (initTask is null)
            return;

        if (_ready)
        {
            _ready = false;
            KamiToolKitLibrary.Dispose();
            return;
        }

        // The library may finish initializing after the plugin is gone; release it then.
        _ = initTask.ContinueWith(
            task =>
            {
                if (!task.IsCompletedSuccessfully)
                    return;

                try
                {
                    KamiToolKitLibrary.DisposeAsync().GetAwaiter().GetResult();
                }
#pragma warning disable CA1031 // Late library cleanup after plugin disposal is best effort.
                catch (Exception)
                {
                }
#pragma warning restore CA1031
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}

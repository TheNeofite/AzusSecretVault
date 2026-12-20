using AzusSecretVault.Core;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace AzusSecretVault.Ping;

/// <summary>A thread-safe copy of the ping statistics for the UI.</summary>
internal readonly record struct PingSnapshot(
    ulong LastRtt,
    double AverageRtt,
    string ServerAddress,
    bool Errored,
    float[] RttTimes);

/// <summary>
/// Background ping loop with TCP-table address detection. Port of PingPlugin's tracker core
/// without the IPC and multiple tracker backends; the DTR bar is provided by the module.
/// </summary>
internal sealed class PingMonitor : IDisposable
{
    private readonly ModuleContext _context;
    private readonly PingSettings _settings;
    private readonly PingAddressDetector _detector;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<float> _rttTimes = new();
    private readonly object _statsGate = new();
    private IPAddress _address = IPAddress.Loopback;
    private ulong _lastRtt;
    private double _averageRtt;
    private bool _errored;
    private Task? _addressTask;
    private Task? _pingTask;
    private bool _started;
    private bool _disposed;

    public PingMonitor(ModuleContext context, PingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);

        _context = context;
        _settings = settings;
        _detector = new PingAddressDetector(context);
    }

    public void Start()
    {
        if (_started || _disposed)
            return;

        _started = true;
        _addressTask = Task.Run(AddressLoopAsync);
        _pingTask = Task.Run(PingLoopAsync);
    }

    public PingSnapshot GetSnapshot()
    {
        lock (_statsGate)
        {
            return new PingSnapshot(
                _lastRtt,
                _averageRtt,
                IPAddress.IsLoopback(_address) ? "-" : _address.ToString(),
                _errored,
                _rttTimes.ToArray());
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
    }

    private async Task AddressLoopAsync()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var address = await _detector.GetAddressAsync().ConfigureAwait(false);
                lock (_statsGate)
                {
                    if (!address.Equals(_address))
                    {
                        _address = address;
                        _rttTimes.Clear();
                        _averageRtt = 0;
                        _lastRtt = 0;
                    }
                }
            }
#pragma warning disable CA1031 // A background detector failure must not stop the ping loop.
            catch (Exception ex)
            {
                _context.PluginLog.Error(ex, "Ping address detection failed.");
            }
#pragma warning restore CA1031

            try
            {
                await Task.Delay(10_000, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task PingLoopAsync()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            IPAddress address;
            lock (_statsGate)
                address = _address;

            if (!IPAddress.IsLoopback(address))
            {
                try
                {
                    var rtt = GetAddressLastRtt(address);
                    var error = (uint)Marshal.GetLastWin32Error();
                    if (error == 0)
                        RecordRtt(rtt);
                    else
                        lock (_statsGate)
                            _errored = true;
                }
#pragma warning disable CA1031 // One failed ping must not stop the loop.
                catch (Exception ex)
                {
                    lock (_statsGate)
                        _errored = true;
                    _context.PluginLog.Error(ex, "Ping measurement failed.");
                }
#pragma warning restore CA1031
            }

            try
            {
                await Task.Delay(3_000, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void RecordRtt(ulong rtt)
    {
        lock (_statsGate)
        {
            _rttTimes.Enqueue(rtt);
            while (_rttTimes.Count > _settings.PingQueueSize)
                _rttTimes.TryDequeue(out _);

            _averageRtt = _rttTimes.Count > 1 ? _rttTimes.Average() : 0;
            _lastRtt = rtt;
            _errored = false;
        }
    }

    private static ulong GetAddressLastRtt(IPAddress address)
    {
        var addressRaw = BitConverter.ToUInt32(address.GetAddressBytes());
        var hopCount = 0u;
        var rtt = 0u;
        return GetRTTAndHopCount(addressRaw, ref hopCount, 51, ref rtt) == 1 ? rtt : 0;
    }

    [DllImport("Iphlpapi.dll", EntryPoint = "GetRTTAndHopCount", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetRTTAndHopCount(uint address, ref uint hopCount, uint maxHops, ref uint rtt);
}

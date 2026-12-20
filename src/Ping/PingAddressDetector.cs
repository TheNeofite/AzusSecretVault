using AzusSecretVault.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace AzusSecretVault.Ping;

/// <summary>
/// Finds the current FFXIV server address from the Windows TCP table, with the client-state
/// data-center mapping as a fallback. Port of PingPlugin's address detectors.
/// </summary>
internal sealed class PingAddressDetector
{
    private const int AF_INET = 2;
    private const int TCP_TABLE_OWNER_PID_CONNECTIONS = 4;
    private const int MIB_TCP_STATE_LISTEN = 2;
    private const uint NoError = 0;
    private const uint InsufficientBuffer = 122;

    private const ushort XIV_MIN_PORT_1 = 54992;
    private const ushort XIV_MAX_PORT_1 = 54994;
    private const ushort XIV_MIN_PORT_2 = 55006;
    private const ushort XIV_MAX_PORT_2 = 55007;
    private const ushort XIV_MIN_PORT_3 = 55021;
    private const ushort XIV_MAX_PORT_3 = 55040;
    private const ushort XIV_MIN_PORT_4 = 55296;
    private const ushort XIV_MAX_PORT_4 = 55551;

    private readonly ModuleContext _context;
    private uint _lastDcId;
    private IPAddress _address = IPAddress.Loopback;
    private bool _tcpTableFailed;

    public PingAddressDetector(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    public async Task<IPAddress> GetAddressAsync()
    {
        var address = IPAddress.Loopback;
        if (!_tcpTableFailed)
        {
            try
            {
                address = ReadTcpTableAddress();
            }
#pragma warning disable CA1031 // Address detection falls back to client state on any failure.
            catch (Exception ex)
            {
                _tcpTableFailed = true;
                _context.PluginLog.Error(ex, "Ping could not read the TCP table; falling back to client state.");
            }
#pragma warning restore CA1031
        }

        if (IPAddress.IsLoopback(address))
        {
            var fallback = IPAddress.Loopback;
            await _context.RunOnFrameworkThread(() => fallback = ReadClientStateAddress()).ConfigureAwait(false);
            address = fallback;
        }

        if (!address.Equals(_address))
            _context.PluginLog.Debug($"Ping server address changed to {address}.");

        _address = address;
        return address;
    }

    private IPAddress ReadClientStateAddress()
    {
        if (!_context.IsLoggedIn || _context.ObjectTable.LocalPlayer is not { } player)
        {
            _address = IPAddress.Loopback;
            return _address;
        }

        uint? dcId;
        try
        {
            dcId = player.CurrentWorld.ValueNullable?.DataCenter.RowId;
            if ((dcId == null || dcId == _lastDcId) && !IPAddress.IsLoopback(_address))
                return _address;

            _lastDcId = dcId ?? 0;
        }
        catch (InvalidOperationException)
        {
            return _address;
        }

        var address = dcId switch
        {
            1 => IPAddress.Parse("119.252.36.6"), // Elemental
            2 => IPAddress.Parse("119.252.36.7"), // Gaia
            3 => IPAddress.Parse("119.252.36.8"), // Mana
            4 => IPAddress.Parse("204.2.29.6"), // Aether
            5 => IPAddress.Parse("204.2.29.7"), // Primal
            6 => IPAddress.Parse("80.239.145.6"), // Chaos
            7 => IPAddress.Parse("80.239.145.7"), // Light
            8 => IPAddress.Parse("204.2.29.8"), // Crystal
            9 => IPAddress.Parse("153.254.80.103"), // Materia
            10 => IPAddress.Parse("119.252.36.9"), // Meteor
            11 => IPAddress.Parse("204.2.29.9"), // Dynamis
            12 => IPAddress.Parse("80.239.145.8"), // Shadow
            _ => IPAddress.Loopback,
        };

        _address = address;
        return address;
    }

    private static IPAddress ReadTcpTableAddress()
    {
        var bufferLength = 0;
        var error = GetExtendedTcpTable(
            IntPtr.Zero,
            ref bufferLength,
            false,
            AF_INET,
            TCP_TABLE_OWNER_PID_CONNECTIONS);
        if (bufferLength <= 0 || (error != NoError && error != InsufficientBuffer))
            return IPAddress.Loopback;

        var tablePointer = Marshal.AllocHGlobal(bufferLength);
        try
        {
            error = GetExtendedTcpTable(
                tablePointer,
                ref bufferLength,
                false,
                AF_INET,
                TCP_TABLE_OWNER_PID_CONNECTIONS);
            if (error != NoError)
                return IPAddress.Loopback;

            var rowSize = Marshal.SizeOf<TcpRow>();
            var entryCount = Marshal.ReadInt32(tablePointer);
            var rows = tablePointer + 4;
            var processId = Environment.ProcessId;
            for (var i = 0; i < entryCount && bufferLength - (4 + i * rowSize) >= rowSize; i++)
            {
                var row = Marshal.PtrToStructure<TcpRow>(rows + i * rowSize);
                if (row.dwState == MIB_TCP_STATE_LISTEN)
                    continue;

                var remoteAddress = new IPAddress(row.dwRemoteAddr);
                if (IPAddress.IsLoopback(remoteAddress))
                    continue;

                // dwRemotePort is a DWORD whose high word is unused; only the low 16 bits are the
                // port, so it must be truncated before the byte order is reversed.
                var portBytes = BitConverter.GetBytes((ushort)row.dwRemotePort).Reverse().ToArray();
                var remotePort = BitConverter.ToUInt16(portBytes, 0);
                if ((int)row.dwOwningPid == processId && InXivPortRange(remotePort))
                    return remoteAddress;
            }

            return IPAddress.Loopback;
        }
        finally
        {
            Marshal.FreeHGlobal(tablePointer);
        }
    }

    private static bool InXivPortRange(ushort port) =>
        port is (>= XIV_MIN_PORT_1 and <= XIV_MAX_PORT_1)
            or (>= XIV_MIN_PORT_2 and <= XIV_MAX_PORT_2)
            or (>= XIV_MIN_PORT_3 and <= XIV_MAX_PORT_3)
            or (>= XIV_MIN_PORT_4 and <= XIV_MAX_PORT_4);

    [DllImport("Iphlpapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int dwOutBufLen,
        bool sort,
        int ipVersion,
        int tblClass,
        uint reserved = 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct TcpRow
    {
        public readonly uint dwState;
        public readonly uint dwLocalAddr;
        public readonly uint dwLocalPort;
        public readonly uint dwRemoteAddr;
        public readonly uint dwRemotePort;
        public readonly uint dwOwningPid;
    }
}

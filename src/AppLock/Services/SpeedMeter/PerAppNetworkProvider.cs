using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace AppLock.Services.SpeedMeter;

/// <summary>
/// Measures live per-app network throughput (bytes/sec) on every sample tick:
/// - When elevated, reads exact per-connection byte counters via TCP EStats.
/// - When unelevated, identifies processes with active non-loopback TCP/UDP sockets and
///   distributes the live NIC throughput (<see cref="NetworkSpeedSample"/>) proportionally
///   by each process's live <c>OtherTransferCount</c> socket I/O delta.
/// </summary>
public sealed class PerAppNetworkProvider
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidAll = 5;
    private const int UdpTableOwnerPid = 1;
    private const int TcpConnectionEstatsData = 1;
    private const uint ErrorAccessDenied = 5;
    private const uint ErrorInsufficientBuffer = 122;

    private readonly Dictionary<string, ulong> _prevConnBytes = new();
    private long _prevEstatsTimestamp;
    private bool _estatsDenied;

    private readonly Dictionary<int, ulong> _prevOtherIoBytes = new();

    public (TopAppStat? Top, IReadOnlyList<TopAppStat> List) Sample(
        double totalNicBytesPerSec,
        string units,
        int decimals)
    {
        if (!_estatsDenied)
        {
            var estats = SampleViaTcpEstats(units, decimals);
            if (!_estatsDenied && estats.HasValue)
            {
                return estats.Value;
            }
        }

        return SampleViaSocketAndIo(totalNicBytesPerSec, units, decimals);
    }

    private (TopAppStat? Top, IReadOnlyList<TopAppStat> List)? SampleViaTcpEstats(string units, int decimals)
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = _prevEstatsTimestamp == 0 ? 0 : (now - _prevEstatsTimestamp) / (double)Stopwatch.Frequency;
        _prevEstatsTimestamp = now;

        var currentConns = new Dictionary<string, (int Pid, ulong Bytes)>();
        bool anySuccess = false;
        bool anyDenied = false;

        ReadTcp4Estats(currentConns, ref anySuccess, ref anyDenied);
        ReadTcp6Estats(currentConns, ref anySuccess, ref anyDenied);

        if (anyDenied && !anySuccess)
        {
            _estatsDenied = true;
            _prevConnBytes.Clear();
            return null;
        }

        var ratesByName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var pidNames = new Dictionary<int, string>();

        if (elapsed > 0.05)
        {
            foreach (var kv in currentConns)
            {
                if (_prevConnBytes.TryGetValue(kv.Key, out var prevBytes) && kv.Value.Bytes >= prevBytes)
                {
                    double delta = kv.Value.Bytes - prevBytes;
                    if (delta > 0)
                    {
                        double rate = delta / elapsed;
                        string name = ResolveProcessName(kv.Value.Pid, pidNames);
                        ratesByName[name] = ratesByName.GetValueOrDefault(name) + rate;
                    }
                }
            }
        }

        _prevConnBytes.Clear();
        foreach (var kv in currentConns)
        {
            _prevConnBytes[kv.Key] = kv.Value.Bytes;
        }

        return BuildResult(ratesByName, units, decimals);
    }

    private (TopAppStat? Top, IReadOnlyList<TopAppStat> List) SampleViaSocketAndIo(
        double totalNicBytesPerSec,
        string units,
        int decimals)
    {
        var activePidCounts = GetActiveNetworkPidCounts();
        var currentIo = new Dictionary<int, ulong>(activePidCounts.Count);
        var deltasByName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var socketCountsByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        double totalIoDelta = 0;

        foreach (var kv in activePidCounts)
        {
            int pid = kv.Key;
            int sockCount = kv.Value;
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (proc.HasExited) continue;

                string name = proc.ProcessName;
                socketCountsByName[name] = socketCountsByName.GetValueOrDefault(name) + sockCount;

                if (!GetProcessIoCounters(proc.Handle, out var counters)) continue;

                ulong currentOther = counters.OtherTransferCount;
                currentIo[pid] = currentOther;

                if (_prevOtherIoBytes.TryGetValue(pid, out var prevOther) && currentOther > prevOther)
                {
                    double delta = currentOther - prevOther;
                    deltasByName[name] = deltasByName.GetValueOrDefault(name) + delta;
                    totalIoDelta += delta;
                }
            }
            catch
            {
                // Protected or exited process; skip cleanly.
            }
        }

        _prevOtherIoBytes.Clear();
        foreach (var kv in currentIo)
        {
            _prevOtherIoBytes[kv.Key] = kv.Value;
        }

        var ratesByName = new Dictionary<string, double>(socketCountsByName.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var name in socketCountsByName.Keys)
        {
            ratesByName[name] = 0;
        }

        if (totalNicBytesPerSec >= 64.0 && totalIoDelta > 0)
        {
            // Attribute live NIC throughput proportionally to each networked app's socket I/O delta.
            foreach (var kv in deltasByName)
            {
                ratesByName[kv.Key] = totalNicBytesPerSec * (kv.Value / totalIoDelta);
            }
        }

        var list = ratesByName
            .OrderByDescending(kv => kv.Value)
            .ThenByDescending(kv => socketCountsByName.GetValueOrDefault(kv.Key))
            .Take(15)
            .Select(kv => new TopAppStat
            {
                Name = kv.Key,
                Value = kv.Value,
                Text = $"{kv.Key} {SpeedFormatter.Format(kv.Value, units, decimals)}"
            })
            .ToList();

        var top = list.FirstOrDefault(x => x.Value >= 1.0) ?? (list.Count > 0 ? list[0] : null);
        return (top, list);
    }

    private static (TopAppStat? Top, IReadOnlyList<TopAppStat> List) BuildResult(
        Dictionary<string, double> ratesByName,
        string units,
        int decimals)
    {
        var list = ratesByName
            .Where(kv => kv.Value >= 1.0)
            .OrderByDescending(kv => kv.Value)
            .Take(15)
            .Select(kv => new TopAppStat
            {
                Name = kv.Key,
                Value = kv.Value,
                Text = $"{kv.Key} {SpeedFormatter.Format(kv.Value, units, decimals)}"
            })
            .ToList();

        return (list.Count > 0 ? list[0] : null, list);
    }

    private static Dictionary<int, int> GetActiveNetworkPidCounts()
    {
        var pids = new Dictionary<int, int>();
        CollectTcp4Pids(pids);
        CollectTcp6Pids(pids);
        CollectUdpPids(AfInet, pids);
        CollectUdpPids(AfInet6, pids);
        return pids;
    }

    private static void AddPidCount(Dictionary<int, int> pids, int pid)
        => pids[pid] = pids.GetValueOrDefault(pid) + 1;

    private static void CollectTcp4Pids(Dictionary<int, int> pids)
    {
        int size = 0;
        uint err = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
        if ((err != ErrorInsufficientBuffer && err != 0) || size <= 0) return;

        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, AfInet, TcpTableOwnerPidAll, 0) != 0) return;
            int count = Marshal.ReadInt32(buf);
            IntPtr rowPtr = buf + 4;
            int rowSize = Marshal.SizeOf<MibTcpRowOwnerPid>();

            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(rowPtr + i * rowSize);
                if (row.dwOwningPid <= 4 || row.dwState != 5) continue;
                // Exclude IPv4 loopback (127.0.0.0/8 -> first octet 0x7F in network byte order) and 0.0.0.0.
                if (row.dwRemoteAddr == 0 || (row.dwRemoteAddr & 0xFF) == 127) continue;
                AddPidCount(pids, (int)row.dwOwningPid);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static void CollectTcp6Pids(Dictionary<int, int> pids)
    {
        int size = 0;
        uint err = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet6, TcpTableOwnerPidAll, 0);
        if ((err != ErrorInsufficientBuffer && err != 0) || size <= 0) return;

        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, AfInet6, TcpTableOwnerPidAll, 0) != 0) return;
            int count = Marshal.ReadInt32(buf);
            IntPtr rowPtr = buf + 4;
            int rowSize = Marshal.SizeOf<MibTcp6RowOwnerPid>();

            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MibTcp6RowOwnerPid>(rowPtr + i * rowSize);
                if (row.dwOwningPid <= 4 || row.dwState != 5) continue;
                if (IsZeroOrLoopbackV6(row.ucRemoteAddr)) continue;
                AddPidCount(pids, (int)row.dwOwningPid);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static void CollectUdpPids(int af, Dictionary<int, int> pids)
    {
        int size = 0;
        uint err = GetExtendedUdpTable(IntPtr.Zero, ref size, false, af, UdpTableOwnerPid, 0);
        if ((err != ErrorInsufficientBuffer && err != 0) || size <= 0) return;

        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedUdpTable(buf, ref size, false, af, UdpTableOwnerPid, 0) != 0) return;
            int count = Marshal.ReadInt32(buf);
            IntPtr rowPtr = buf + 4;
            int rowSize = af == AfInet
                ? Marshal.SizeOf<MibUdpRowOwnerPid>()
                : Marshal.SizeOf<MibUdp6RowOwnerPid>();

            for (int i = 0; i < count; i++)
            {
                if (af == AfInet)
                {
                    var row = Marshal.PtrToStructure<MibUdpRowOwnerPid>(rowPtr + i * rowSize);
                    if (row.dwOwningPid > 4 && (row.dwLocalAddr & 0xFF) != 127)
                    {
                        AddPidCount(pids, (int)row.dwOwningPid);
                    }
                }
                else
                {
                    var row = Marshal.PtrToStructure<MibUdp6RowOwnerPid>(rowPtr + i * rowSize);
                    if (row.dwOwningPid > 4 && !IsLoopbackOnlyV6(row.ucLocalAddr))
                    {
                        AddPidCount(pids, (int)row.dwOwningPid);
                    }
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static bool IsZeroOrLoopbackV6(byte[]? addr)
    {
        if (addr == null || addr.Length < 16) return true;
        bool allZero = true;
        for (int i = 0; i < 15; i++)
        {
            if (addr[i] != 0) { allZero = false; break; }
        }
        return allZero && (addr[15] == 0 || addr[15] == 1);
    }

    private static bool IsLoopbackOnlyV6(byte[]? addr)
    {
        if (addr == null || addr.Length < 16) return false;
        for (int i = 0; i < 15; i++)
        {
            if (addr[i] != 0) return false;
        }
        return addr[15] == 1;
    }

    private static string ResolveProcessName(int pid, Dictionary<int, string> cache)
    {
        if (cache.TryGetValue(pid, out var cached)) return cached;
        string name;
        try
        {
            using var p = Process.GetProcessById(pid);
            name = p.ProcessName;
        }
        catch
        {
            name = $"pid {pid}";
        }
        cache[pid] = name;
        return name;
    }

    private static void ReadTcp4Estats(
        Dictionary<string, (int Pid, ulong Bytes)> output,
        ref bool anySuccess,
        ref bool anyDenied)
    {
        int size = 0;
        uint err = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
        if ((err != ErrorInsufficientBuffer && err != 0) || size <= 0) return;

        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, AfInet, TcpTableOwnerPidAll, 0) != 0) return;
            int count = Marshal.ReadInt32(buf);
            IntPtr rowPtr = buf + 4;
            int rowSize = Marshal.SizeOf<MibTcpRowOwnerPid>();

            var rw = new byte[] { 1 };
            var rod = new byte[128];

            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(rowPtr + i * rowSize);
                if (row.dwOwningPid <= 4 || row.dwState != 5) continue;

                var tcpRow = new MibTcpRowLh
                {
                    dwState = row.dwState,
                    dwLocalAddr = row.dwLocalAddr,
                    dwLocalPort = row.dwLocalPort,
                    dwRemoteAddr = row.dwRemoteAddr,
                    dwRemotePort = row.dwRemotePort
                };

                uint getErr = GetPerTcpConnectionEStats(ref tcpRow, TcpConnectionEstatsData, rw, 0, (uint)rw.Length,
                    IntPtr.Zero, 0, 0, rod, 0, (uint)rod.Length);

                if (getErr != 0 || rw[0] == 0)
                {
                    uint setErr = SetPerTcpConnectionEStats(ref tcpRow, TcpConnectionEstatsData, rw, 0, (uint)rw.Length, 0);
                    if (setErr == ErrorAccessDenied)
                    {
                        anyDenied = true;
                        continue;
                    }
                    if (setErr == 0)
                    {
                        getErr = GetPerTcpConnectionEStats(ref tcpRow, TcpConnectionEstatsData, rw, 0, (uint)rw.Length,
                            IntPtr.Zero, 0, 0, rod, 0, (uint)rod.Length);
                    }
                }

                if (getErr == 0)
                {
                    anySuccess = true;
                    ulong bytesOut = BitConverter.ToUInt64(rod, 0);
                    ulong bytesIn = BitConverter.ToUInt64(rod, 16);
                    string key = $"4:{row.dwOwningPid}:{row.dwLocalAddr}:{row.dwLocalPort}:{row.dwRemoteAddr}:{row.dwRemotePort}";
                    output[key] = ((int)row.dwOwningPid, bytesOut + bytesIn);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static void ReadTcp6Estats(
        Dictionary<string, (int Pid, ulong Bytes)> output,
        ref bool anySuccess,
        ref bool anyDenied)
    {
        int size = 0;
        uint err = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet6, TcpTableOwnerPidAll, 0);
        if ((err != ErrorInsufficientBuffer && err != 0) || size <= 0) return;

        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, AfInet6, TcpTableOwnerPidAll, 0) != 0) return;
            int count = Marshal.ReadInt32(buf);
            IntPtr rowPtr = buf + 4;
            int rowSize = Marshal.SizeOf<MibTcp6RowOwnerPid>();

            var rw = new byte[] { 1 };
            var rod = new byte[128];

            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MibTcp6RowOwnerPid>(rowPtr + i * rowSize);
                if (row.dwOwningPid <= 4 || row.dwState != 5) continue;

                var tcp6Row = new MibTcp6Row
                {
                    State = row.dwState,
                    LocalAddr = row.ucLocalAddr,
                    dwLocalScopeId = row.dwLocalScopeId,
                    dwLocalPort = row.dwLocalPort,
                    RemoteAddr = row.ucRemoteAddr,
                    dwRemoteScopeId = row.dwRemoteScopeId,
                    dwRemotePort = row.dwRemotePort
                };

                uint getErr = GetPerTcp6ConnectionEStats(ref tcp6Row, TcpConnectionEstatsData, rw, 0, (uint)rw.Length,
                    IntPtr.Zero, 0, 0, rod, 0, (uint)rod.Length);

                if (getErr != 0 || rw[0] == 0)
                {
                    uint setErr = SetPerTcp6ConnectionEStats(ref tcp6Row, TcpConnectionEstatsData, rw, 0, (uint)rw.Length, 0);
                    if (setErr == ErrorAccessDenied)
                    {
                        anyDenied = true;
                        continue;
                    }
                    if (setErr == 0)
                    {
                        getErr = GetPerTcp6ConnectionEStats(ref tcp6Row, TcpConnectionEstatsData, rw, 0, (uint)rw.Length,
                            IntPtr.Zero, 0, 0, rod, 0, (uint)rod.Length);
                    }
                }

                if (getErr == 0)
                {
                    anySuccess = true;
                    ulong bytesOut = BitConverter.ToUInt64(rod, 0);
                    ulong bytesIn = BitConverter.ToUInt64(rod, 16);
                    string key = $"6:{row.dwOwningPid}:{row.dwLocalPort}:{row.dwRemotePort}";
                    output[key] = ((int)row.dwOwningPid, bytesOut + bytesIn);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint dwState;
        public uint dwLocalAddr;
        public uint dwLocalPort;
        public uint dwRemoteAddr;
        public uint dwRemotePort;
        public uint dwOwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowLh
    {
        public uint dwState;
        public uint dwLocalAddr;
        public uint dwLocalPort;
        public uint dwRemoteAddr;
        public uint dwRemotePort;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcp6RowOwnerPid
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] ucLocalAddr;
        public uint dwLocalScopeId;
        public uint dwLocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] ucRemoteAddr;
        public uint dwRemoteScopeId;
        public uint dwRemotePort;
        public uint dwState;
        public uint dwOwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcp6Row
    {
        public uint State;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] LocalAddr;
        public uint dwLocalScopeId;
        public uint dwLocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] RemoteAddr;
        public uint dwRemoteScopeId;
        public uint dwRemotePort;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibUdpRowOwnerPid
    {
        public uint dwLocalAddr;
        public uint dwLocalPort;
        public uint dwOwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibUdp6RowOwnerPid
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] ucLocalAddr;
        public uint dwLocalScopeId;
        public uint dwLocalPort;
        public uint dwOwningPid;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS lpIoCounters);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int pdwSize,
        bool bOrder,
        int ulAf,
        int tableClass,
        uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(
        IntPtr pUdpTable,
        ref int pdwSize,
        bool bOrder,
        int ulAf,
        int tableClass,
        uint reserved);

    [DllImport("iphlpapi.dll")]
    private static extern uint SetPerTcpConnectionEStats(
        ref MibTcpRowLh row,
        int estatsType,
        byte[] rw,
        uint rwVersion,
        uint rwSize,
        uint offset);

    [DllImport("iphlpapi.dll")]
    private static extern uint GetPerTcpConnectionEStats(
        ref MibTcpRowLh row,
        int estatsType,
        byte[] rw,
        uint rwVersion,
        uint rwSize,
        IntPtr ros,
        uint rosVersion,
        uint rosSize,
        byte[] rod,
        uint rodVersion,
        uint rodSize);

    [DllImport("iphlpapi.dll")]
    private static extern uint SetPerTcp6ConnectionEStats(
        ref MibTcp6Row row,
        int estatsType,
        byte[] rw,
        uint rwVersion,
        uint rwSize,
        uint offset);

    [DllImport("iphlpapi.dll")]
    private static extern uint GetPerTcp6ConnectionEStats(
        ref MibTcp6Row row,
        int estatsType,
        byte[] rw,
        uint rwVersion,
        uint rwSize,
        IntPtr ros,
        uint rosVersion,
        uint rosSize,
        byte[] rod,
        uint rodVersion,
        uint rodSize);
}

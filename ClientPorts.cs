using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

internal static class ClientPorts
{
    private const int AddressFamilyIPv4 = 2;
    private const int OwnerPidListeners = 3;
    private const uint InsufficientBuffer = 122;
    private const uint Loopback = 0x0100007f; // 127.0.0.1 in a Windows DWORD.

    // Only allow known executable names and common release suffixes.
    private static readonly Regex ClientName = new Regex(
        @"\A(?:BoostNetCore|(?:verge-)?mihomo|clash(?:[.-](?:meta|premium))?|FlClashCore|" +
        @"sing-box|v2rayN|(?:v2ray|xray)(?:-core)?|hysteria2?|ShadowsocksR?|ss-local|sslocal|privoxy)" +
        @"(?:-alpha|-beta|-stable)?(?:-v?[0-9]+(?:\.[0-9]+){1,3})?" +
        @"(?:-win(?:dows)?-?(?:amd64|arm64|386|x64|x86|64|32)(?:-compatible|-v[1-4])?)?" +
        @"(?:-v?[0-9]+(?:\.[0-9]+){1,3})?\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    private struct TcpRow
    {
        internal uint State, LocalAddress, LocalPort, RemoteAddress, RemotePort, OwnerPid;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetExtendedTcpTable(IntPtr buffer, ref int size,
        bool sort, int family, int tableClass, uint reserved);

    internal static IEnumerable<KeyValuePair<int, string>> GetIPv4()
    {
        try
        {
            int size = 0;
            uint result = GetExtendedTcpTable(IntPtr.Zero, ref size, false,
                AddressFamilyIPv4, OwnerPidListeners, 0);
            // A listener may appear between the size query and the snapshot.
            for (int attempt = 0; result == InsufficientBuffer && attempt < 3; attempt++)
            {
                if (size < sizeof(int) || size > 16 * 1024 * 1024) break;
                int capacity = size;
                IntPtr buffer = Marshal.AllocHGlobal(capacity);
                try
                {
                    result = GetExtendedTcpTable(buffer, ref size, false,
                        AddressFamilyIPv4, OwnerPidListeners, 0);
                    if (result == 0) return ReadListeners(buffer, capacity);
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }
        catch (Exception) { /* Optional discovery can be unavailable on some hosts. */ }
        return new KeyValuePair<int, string>[0];
    }

    private static IEnumerable<KeyValuePair<int, string>> ReadListeners(IntPtr buffer, int capacity)
    {
        int rowSize = Marshal.SizeOf(typeof(TcpRow));
        int count = Marshal.ReadInt32(buffer);
        var names = new Dictionary<uint, string>();
        var ports = new SortedDictionary<int, string>();
        if (count < 0 || count > (capacity - sizeof(int)) / rowSize) return ports;
        for (int i = 0; i < count; ++i)
        {
            IntPtr entry = IntPtr.Add(buffer, sizeof(int) + i * rowSize);
            TcpRow row = (TcpRow)Marshal.PtrToStructure(entry, typeof(TcpRow));
            if (row.State != 2 || (row.LocalAddress != 0 && row.LocalAddress != Loopback)) continue;
            int port = unchecked((ushort)IPAddress.NetworkToHostOrder((short)row.LocalPort));
            if (port < 1024 || row.OwnerPid == 0 || row.OwnerPid > int.MaxValue) continue;
            string name;
            if (!names.TryGetValue(row.OwnerPid, out name))
            {
                name = null;
                try
                {
                    using (Process process = Process.GetProcessById((int)row.OwnerPid))
                    {
                        string candidate = process.ProcessName;
                        if (ClientName.IsMatch(candidate)) name = candidate;
                    }
                }
                catch (Exception) { /* The owner may have exited or denied access. */ }
                names[row.OwnerPid] = name;
            }
            if (name != null) ports[port] = name;
        }
        return ports;
    }
}

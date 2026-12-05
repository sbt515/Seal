using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Seal.Models;

namespace Seal.Services;

public static class PortProbe
{
    const int AfInet = 2;
    const int AfInet6 = 23;
    const int TcpOwnerPidAll = 5;
    const int UdpOwnerPid = 1;

    static readonly Dictionary<int, string> Known = new()
    {
        [20] = "FTP data",
        [21] = "FTP",
        [22] = "SSH",
        [23] = "Telnet",
        [25] = "SMTP",
        [53] = "DNS",
        [67] = "DHCP",
        [68] = "DHCP",
        [80] = "HTTP",
        [110] = "POP3",
        [123] = "NTP",
        [135] = "RPC",
        [137] = "NetBIOS",
        [138] = "NetBIOS",
        [139] = "NetBIOS",
        [143] = "IMAP",
        [389] = "LDAP",
        [443] = "HTTPS",
        [445] = "SMB",
        [500] = "IKE",
        [587] = "SMTP",
        [993] = "IMAPS",
        [995] = "POP3S",
        [1433] = "SQL Server",
        [1900] = "SSDP",
        [3306] = "MySQL",
        [3389] = "Remote Desktop",
        [5353] = "mDNS",
        [5355] = "LLMNR",
        [5357] = "Web Services",
        [7680] = "Delivery Optimization"
    };

    public static List<PortRow> Read()
    {
        var rows = new List<PortRow>();
        rows.AddRange(ReadTcp(AfInet, ipv6: false));
        rows.AddRange(ReadTcp(AfInet6, ipv6: true));
        rows.AddRange(ReadUdp(AfInet, ipv6: false));
        rows.AddRange(ReadUdp(AfInet6, ipv6: true));

        var names = new Dictionary<int, string>();
        foreach (var row in rows)
        {
            if (row.Pid <= 0 || names.ContainsKey(row.Pid))
                continue;
            names[row.Pid] = ProcessName(row.Pid);
        }

        return rows.Select(row => row with { Process = row.Pid <= 0 ? "—" : names.GetValueOrDefault(row.Pid, "—") }).ToList();
    }

    static List<PortRow> ReadTcp(int family, bool ipv6)
    {
        var rows = new List<PortRow>();
        var buffer = IntPtr.Zero;
        try
        {
            TableProbe probe = (IntPtr ptr, ref int size) => GetExtendedTcpTable(ptr, ref size, true, family, TcpOwnerPidAll, 0);
            buffer = Allocate(probe, out var bufferSize);
            if (buffer == IntPtr.Zero)
                return rows;

            var count = Marshal.ReadInt32(buffer);
            var rowSize = ipv6 ? 56 : 24;
            const int start = 4;
            count = Math.Min(count, Math.Max(0, (bufferSize - start) / rowSize));
            for (var index = 0; index < count; index++)
            {
                var row = IntPtr.Add(buffer, start + index * rowSize);
                int state;
                int pid;
                IPAddress localAddress;
                IPAddress remoteAddress;
                int localPort;
                int remotePort;
                if (ipv6)
                {
                    localAddress = ReadIp(row, 0, 16);
                    localPort = ReadPort(row, 20);
                    remoteAddress = ReadIp(row, 24, 16);
                    remotePort = ReadPort(row, 44);
                    state = Marshal.ReadInt32(row, 48);
                    pid = Marshal.ReadInt32(row, 52);
                }
                else
                {
                    state = Marshal.ReadInt32(row, 0);
                    localAddress = ReadIp(row, 4, 4);
                    localPort = ReadPort(row, 8);
                    remoteAddress = ReadIp(row, 12, 4);
                    remotePort = ReadPort(row, 16);
                    pid = Marshal.ReadInt32(row, 20);
                }

                var stateName = TcpState(state);
                var listening = stateName == "Listen";
                rows.Add(new PortRow
                {
                    Protocol = "TCP",
                    Local = Endpoint(localAddress, localPort),
                    Remote = listening ? "—" : Endpoint(remoteAddress, remotePort),
                    State = stateName,
                    Pid = pid,
                    Service = ServiceName(listening ? localPort : remotePort)
                });
            }
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
        }

        return rows;
    }

    static List<PortRow> ReadUdp(int family, bool ipv6)
    {
        var rows = new List<PortRow>();
        var buffer = IntPtr.Zero;
        try
        {
            TableProbe probe = (IntPtr ptr, ref int size) => GetExtendedUdpTable(ptr, ref size, true, family, UdpOwnerPid, 0);
            buffer = Allocate(probe, out var bufferSize);
            if (buffer == IntPtr.Zero)
                return rows;

            var count = Marshal.ReadInt32(buffer);
            var rowSize = ipv6 ? 28 : 12;
            count = Math.Min(count, Math.Max(0, (bufferSize - 4) / rowSize));
            for (var index = 0; index < count; index++)
            {
                var row = IntPtr.Add(buffer, 4 + index * rowSize);
                IPAddress local;
                int port;
                int pid;
                if (ipv6)
                {
                    local = ReadIp(row, 0, 16);
                    port = ReadPort(row, 20);
                    pid = Marshal.ReadInt32(row, 24);
                }
                else
                {
                    local = ReadIp(row, 0, 4);
                    port = ReadPort(row, 4);
                    pid = Marshal.ReadInt32(row, 8);
                }

                rows.Add(new PortRow
                {
                    Protocol = "UDP",
                    Local = Endpoint(local, port),
                    Remote = "—",
                    State = "Listen",
                    Pid = pid,
                    Service = ServiceName(port)
                });
            }
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
        }

        return rows;
    }

    delegate uint TableProbe(IntPtr table, ref int size);

    static IntPtr Allocate(TableProbe probe, out int size)
    {
        size = 0;
        var result = probe(IntPtr.Zero, ref size);
        if (result != 0 && result != 122)
            return IntPtr.Zero;
        for (var attempt = 0; attempt < 5 && size > 0; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            result = probe(buffer, ref size);
            if (result == 0)
                return buffer;
            Marshal.FreeHGlobal(buffer);
            if (result != 122)
                return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    static IPAddress ReadIp(IntPtr row, int offset, int length)
    {
        var bytes = new byte[length];
        Marshal.Copy(IntPtr.Add(row, offset), bytes, 0, length);
        return new IPAddress(bytes);
    }

    static int ReadPort(IntPtr row, int offset) =>
        (Marshal.ReadByte(row, offset) << 8) | Marshal.ReadByte(row, offset + 1);

    static string Endpoint(IPAddress address, int port)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return $"[{address}]:{port}";
        return $"{address}:{port}";
    }

    static string ServiceName(int port) => Known.TryGetValue(port, out var name) ? name : "—";

    static string ProcessName(int pid)
    {
        if (pid == 4)
            return "System";
        try
        {
            using var process = Process.GetProcessById(pid);
            return string.IsNullOrEmpty(process.ProcessName) ? "—" : process.ProcessName;
        }
        catch
        {
            return "—";
        }
    }

    static string TcpState(int state) => state switch
    {
        1 => "Closed",
        2 => "Listen",
        3 => "Syn sent",
        4 => "Syn received",
        5 => "Established",
        6 => "Fin wait 1",
        7 => "Fin wait 2",
        8 => "Close wait",
        9 => "Closing",
        10 => "Last ack",
        11 => "Time wait",
        12 => "Delete",
        _ => "Other"
    };

    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);
}

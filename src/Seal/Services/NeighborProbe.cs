using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Seal.Models;

namespace Seal.Services;

public readonly record struct RawNeighbor(string Ip, string Mac, string State, int InterfaceIndex, bool RouterFlag);

public readonly record struct AdapterRef(string Name, int Index, string IPv4);

public static class NeighborProbe
{
    public static List<RawNeighbor> Read()
    {
        List<RawNeighbor> native;
        try
        {
            native = ReadNative();
        }
        catch
        {
            native = [];
        }

        var arp = ReadArp();
        var nativeIps = native.Select(item => item.Ip).ToHashSet(StringComparer.Ordinal);
        var arpIps = arp.Select(item => item.Ip).ToHashSet(StringComparer.Ordinal);
        if (nativeIps.Count == 0)
            return arp;
        if (arpIps.Count == 0)
            return native;
        return nativeIps.Overlaps(arpIps) ? native : arp;
    }

    public static List<NeighborReport> Decorate(IReadOnlyList<RawNeighbor> raw, IReadOnlyList<AdapterRef> adapters, string gateway, int primaryIndex)
    {
        var names = adapters.GroupBy(adapter => adapter.Index).ToDictionary(group => group.Key, group => group.First().Name);
        var ours = adapters.Select(adapter => adapter.IPv4).Where(ip => ip.Length > 0).ToHashSet(StringComparer.Ordinal);

        return raw
            .Where(item => Interesting(item.Ip, item.Mac) && !ours.Contains(item.Ip) && item.State is not ("Unreachable" or "Incomplete" or "Unknown"))
            .GroupBy(item => item.Ip)
            .Select(group => group
                .OrderByDescending(item => item.InterfaceIndex == primaryIndex)
                .ThenByDescending(item => item.State == "Reachable")
                .First())
            .Select(item =>
            {
                var gatewayHit = item.Ip == gateway;
                return new NeighborReport
                {
                    Ip = item.Ip,
                    Mac = item.Mac,
                    Vendor = OuiLookup.Vendor(item.Mac),
                    State = item.State,
                    AdapterName = names.TryGetValue(item.InterfaceIndex, out var name) ? name : "—",
                    IsGateway = gatewayHit,
                    IsRouter = gatewayHit || item.RouterFlag
                };
            })
            .OrderByDescending(item => item.IsGateway)
            .ThenBy(item => item.State == "Reachable" ? 0 : item.State == "Stale" ? 1 : 2)
            .ThenBy(item => IpKey(item.Ip))
            .ToList();
    }

    static List<RawNeighbor> ReadNative()
    {
        var list = new List<RawNeighbor>();
        if (GetIpNetTable2(2, out var table) != 0 || table == IntPtr.Zero)
            return list;

        try
        {
            var count = Marshal.ReadInt32(table);
            var header = IntPtr.Size == 8 ? 8 : 4;
            const int rowSize = 88;
            for (var index = 0; index < count; index++)
            {
                var row = IntPtr.Add(table, header + index * rowSize);
                var family = (ushort)Marshal.ReadInt16(row);
                if (family != 2)
                    continue;

                var ipBytes = new byte[4];
                Marshal.Copy(IntPtr.Add(row, 4), ipBytes, 0, 4);
                var ip = new IPAddress(ipBytes).ToString();
                var interfaceIndex = Marshal.ReadInt32(row, 28);
                var length = Math.Clamp(Marshal.ReadInt32(row, 72), 0, 32);
                var state = (uint)Marshal.ReadInt32(row, 76);
                var flags = Marshal.ReadByte(row, 80);
                if (length < 6)
                    continue;
                var macBytes = new byte[6];
                Marshal.Copy(IntPtr.Add(row, 40), macBytes, 0, 6);
                list.Add(new RawNeighbor(ip, Format.Mac(macBytes), StateName(state), interfaceIndex, (flags & 1) != 0));
            }
        }
        finally
        {
            FreeMibTable(table);
        }

        return list;
    }

    static List<RawNeighbor> ReadArp()
    {
        var list = new List<RawNeighbor>();
        try
        {
            var encoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            var start = new ProcessStartInfo("arp", "-a")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = encoding
            };
            using var process = Process.Start(start);
            if (process == null)
                return list;
            var text = process.StandardOutput.ReadToEnd();
            process.WaitForExit(4000);
            var interfaceIndex = 0;
            foreach (var line in text.Split('\n'))
            {
                var head = Regex.Match(line, @"Interface:\s+\d+\.\d+\.\d+\.\d+\s+---\s+0x([0-9A-Fa-f]+)");
                if (head.Success)
                {
                    interfaceIndex = Convert.ToInt32(head.Groups[1].Value, 16);
                    continue;
                }

                var row = Regex.Match(line, @"^\s*(\d+\.\d+\.\d+\.\d+)\s+([0-9A-Fa-f]{2}(?:-[0-9A-Fa-f]{2}){5})\s+(\w+)");
                if (!row.Success)
                    continue;
                var mac = row.Groups[2].Value.Replace('-', ':').ToUpperInvariant();
                var state = row.Groups[3].Value.Equals("static", StringComparison.OrdinalIgnoreCase) ? "Permanent" : "Reachable";
                list.Add(new RawNeighbor(row.Groups[1].Value, mac, state, interfaceIndex, false));
            }
        }
        catch
        {
            return list;
        }

        return list;
    }

    static bool Interesting(string ip, string mac)
    {
        if (!IPAddress.TryParse(ip, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        var bytes = address.GetAddressBytes();
        if (bytes[0] is 0 or >= 224 || bytes[3] == 255)
            return false;
        var upper = mac.ToUpperInvariant();
        if (upper is "FF:FF:FF:FF:FF:FF" or "00:00:00:00:00:00")
            return false;
        if (upper.StartsWith("01:00:5E", StringComparison.Ordinal) || upper.StartsWith("33:33", StringComparison.Ordinal))
            return false;
        return true;
    }

    static uint IpKey(string ip)
    {
        if (IPAddress.TryParse(ip, out var address) && address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return (uint)((bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3]);
        }

        return uint.MaxValue;
    }

    static string StateName(uint state) => state switch
    {
        0 => "Unreachable",
        1 => "Incomplete",
        2 => "Probe",
        3 => "Delay",
        4 => "Stale",
        5 => "Reachable",
        6 => "Permanent",
        _ => "Unknown"
    };

    [DllImport("iphlpapi.dll")]
    static extern int GetIpNetTable2(ushort family, out IntPtr table);

    [DllImport("iphlpapi.dll")]
    static extern void FreeMibTable(IntPtr table);
}

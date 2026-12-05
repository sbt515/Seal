using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Seal.Models;

namespace Seal.Services;

public static class NetworkCensus
{
    public static async Task<HealthSnapshot> CollectAsync(CancellationToken ct, IProgress<string>? progress)
    {
        progress?.Report("Reading adapters, ports, and devices");
        var warnings = new List<string>();
        var before = ReadCounters();
        var started = Stopwatch.StartNew();

        var wifiTask = Guard(() => WifiProbe.Read(), WifiSnapshot.Empty, warnings, "Wi-Fi details could not be read.", ct);
        var wmiTask = Guard(() => WmiProbe.Read(), new WmiSnapshot(), warnings, "Adapter hardware details could not be read.", ct);
        var portTask = Guard(PortProbe.Read, new List<PortRow>(), warnings, "Open ports could not be listed.", ct);
        var neighborTask = Guard(NeighborProbe.Read, new List<RawNeighbor>(), warnings, "Nearby devices could not be listed.", ct);
        var traceTask = TraceAsync(ct);
        var ouiTask = Task.Run(OuiLookup.Warm, ct);

        await Task.WhenAll(wifiTask, wmiTask, portTask, neighborTask, traceTask, ouiTask);

        var wifi = await wifiTask;
        var wmi = await wmiTask;
        if (!string.IsNullOrEmpty(wifi.Warning))
            warnings.Add(wifi.Warning);
        warnings.AddRange(wmi.Warnings);

        var drafts = BuildDrafts(wifi, wmi, RouteProbe.BestInterfaceTo("1.1.1.1"), warnings);
        var primary = drafts.FirstOrDefault(item => item.IsPrimary);

        progress?.Report("Measuring latency");
        var pings = await PingProbe.MeasureAsync(string.IsNullOrEmpty(primary?.Gateway) ? null : primary.Gateway, ct);
        if (started.Elapsed < TimeSpan.FromMilliseconds(800))
            await Task.Delay(TimeSpan.FromMilliseconds(800) - started.Elapsed, ct);

        var seconds = Math.Max(started.Elapsed.TotalSeconds, 0.001);
        ApplyThroughput(drafts, before, ReadCounters(), seconds);

        var adapters = drafts
            .OrderByDescending(item => item.IsPrimary)
            .ThenBy(item => item.IsUp ? 0 : 1)
            .ThenBy(item => item.Kind switch { "Wi-Fi" => 0, "Ethernet" => 1, "Bluetooth" => 2, _ => 3 })
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ToReport)
            .ToList();
        var refs = adapters.Select(item => new AdapterRef(item.Name, item.InterfaceIndex, item.IPv4)).ToList();
        var neighbors = NeighborProbe.Decorate(await neighborTask, refs, primary?.Gateway ?? "", primary?.Index ?? -1);
        var (publicIp, place) = await traceTask;

        var snapshot = new HealthSnapshot
        {
            TakenAt = DateTime.Now,
            Machine = Environment.MachineName,
            PublicIp = publicIp,
            PublicPlace = place,
            Adapters = adapters,
            RouterPing = pings.Router,
            InternetPing = pings.Internet,
            Neighbors = neighbors,
            Ports = await portTask,
            Warnings = warnings.Distinct().ToList()
        };

        return snapshot with
        {
            Findings = HealthAnalyzer.Analyze(adapters, snapshot.Primary, snapshot.RouterPing, snapshot.InternetPing, publicIp, snapshot.Warnings)
        };
    }

    static List<Draft> BuildDrafts(WifiSnapshot wifi, WmiSnapshot wmi, int? bestIndex, List<string> warnings)
    {
        var drafts = new List<Draft>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            try
            {
                drafts.Add(ReadNic(nic, wifi, wmi));
            }
            catch (Exception ex)
            {
                warnings.Add($"Skipped {nic.Name}. " + Short(ex.Message));
            }
        }

        var primaryId = bestIndex is int index
            ? drafts.FirstOrDefault(item => item.Index == index && item.IsUp)?.Id
            : null;
        primaryId ??= drafts
            .Where(item => item.IsUp && item.Gateway.Length > 0)
            .OrderBy(item => item.IsVirtual ? 2 : item.Kind == "Ethernet" ? 0 : 1)
            .ThenByDescending(item => item.LinkSpeedBps)
            .FirstOrDefault()?.Id;

        foreach (var draft in drafts)
            draft.IsPrimary = primaryId != null && draft.Id == primaryId;
        return drafts;
    }

    static Draft ReadNic(NetworkInterface nic, WifiSnapshot wifi, WmiSnapshot wmi)
    {
        wmi.Adapters.TryGetValue(nic.Name, out var hardware);
        var description = nic.Description ?? "";
        var kind = Classify(nic, description, hardware);
        IPInterfaceProperties? props = null;
        try { props = nic.GetIPProperties(); } catch { /* some virtual adapters refuse */ }

        var index = -1;
        var mtu = 0;
        var dhcp = false;
        try
        {
            if (nic.Supports(NetworkInterfaceComponent.IPv4))
            {
                var ipv4 = props?.GetIPv4Properties();
                index = ipv4?.Index ?? -1;
                mtu = ipv4?.Mtu ?? 0;
                dhcp = ipv4?.IsDhcpEnabled ?? false;
            }
        }
        catch
        {
            // No IPv4 binding on this adapter.
        }

        var v4 = props?.UnicastAddresses
            .Where(item => item.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(item.Address))
            .OrderBy(item => item.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal) ? 1 : 0)
            .FirstOrDefault();
        var v6 = props?.UnicastAddresses.FirstOrDefault(item =>
            item.Address.AddressFamily == AddressFamily.InterNetworkV6 &&
            !item.Address.IsIPv6LinkLocal &&
            !IPAddress.IsLoopback(item.Address));
        var gateway = props?.GatewayAddresses
            .Select(item => item.Address)
            .FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork)
            ?.ToString() ?? "";
        var dns = props == null
            ? ""
            : string.Join(", ", props.DnsAddresses
                .Where(address => !address.ToString().StartsWith("fec0:", StringComparison.OrdinalIgnoreCase))
                .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                .Take(4)
                .Select(address => address.ToString()));

        // A disconnected adapter keeps its last automatic address and DNS. Those are not in use.
        if (nic.OperationalStatus != OperationalStatus.Up)
        {
            if (v4?.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal) == true)
                v4 = null;
            dns = "";
            gateway = "";
        }

        wifi.Interfaces.TryGetValue(nic.Name, out var iface);
        wifi.Drivers.TryGetValue(nic.Name, out var driver);
        if (iface == null && kind == "Wi-Fi" && wifi.Interfaces.Count == 1)
            iface = wifi.Interfaces.Values.First();
        if (driver == null && kind == "Wi-Fi" && wifi.Drivers.Count == 1)
            driver = wifi.Drivers.Values.First();

        var capacity = CapacityCatalog.Describe(description, kind, driver?.RadioTypes ?? "");
        WifiReport? report = null;
        if (kind == "Wi-Fi" && (iface != null || driver != null))
        {
            var rx = iface?.RxMbps;
            var tx = iface?.TxMbps;
            report = new WifiReport
            {
                Ssid = iface?.Ssid ?? "",
                Bssid = iface?.Bssid ?? "",
                Radio = iface?.Radio ?? "",
                Auth = iface?.Auth ?? "",
                Cipher = iface?.Cipher ?? "",
                Profile = iface?.Profile ?? "",
                Band = iface?.Band ?? "",
                SupportedRadios = driver?.RadioTypes ?? "",
                Channel = iface?.Channel,
                SignalPercent = iface?.SignalPercent,
                RxMbps = rx is > 0 ? rx : null,
                TxMbps = tx is > 0 ? tx : null,
                WidthEstimate = nic.OperationalStatus == OperationalStatus.Up
                    ? CapacityCatalog.EstimateWidth(capacity.Streams, rx is > 0 ? rx : tx) ?? ""
                    : ""
            };
        }

        var speed = nic.Speed;
        if (speed < 0)
            speed = 0;

        return new Draft
        {
            Id = nic.Id,
            Name = nic.Name,
            Description = description,
            Kind = kind,
            IsVirtual = kind == "Virtual",
            IsUp = nic.OperationalStatus == OperationalStatus.Up,
            Index = index,
            Mac = Format.Mac(nic.GetPhysicalAddress()?.GetAddressBytes() ?? []),
            IPv4 = v4?.Address.ToString() ?? "",
            Prefix = v4 == null ? 0 : PrefixOf(v4),
            IPv6 = v6?.Address.ToString() ?? "",
            Gateway = gateway,
            Dns = dns,
            Dhcp = dhcp,
            Mtu = mtu,
            LinkSpeedBps = speed,
            DriverVersion = First(hardware?.DriverVersion, driver?.Version),
            DriverDate = First(hardware?.DriverDate, PrettyDate(driver?.Date ?? "")),
            Ndis = hardware?.NdisVersion ?? "",
            Pci = hardware?.Pci ?? "",
            Pcie = hardware?.Pcie ?? "",
            FullDuplex = hardware?.FullDuplex,
            Wifi = report,
            Capacity = capacity,
            Settings = SettingRows(hardware)
        };
    }

    static string Classify(NetworkInterface nic, string description, WmiAdapter? hardware)
    {
        var name = nic.Name ?? "";
        var blob = name + " " + description;
        var virtualHint = hardware?.Virtual == true
            || nic.NetworkInterfaceType is NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp
            || Contains(blob, "vEthernet")
            || Contains(blob, "Hyper-V")
            || Contains(blob, "Virtual")
            || Contains(blob, "WAN Miniport")
            || Contains(blob, "Teredo")
            || Contains(blob, "isatap")
            || Contains(blob, "Loopback");
        if (virtualHint)
            return "Virtual";
        if (Contains(blob, "Bluetooth") || hardware?.NdisMedium == 10)
            return "Bluetooth";
        if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 || hardware?.NdisMedium == 9 || Contains(blob, "Wi-Fi") || Contains(blob, "Wireless"))
            return "Wi-Fi";
        return "Ethernet";
    }

    static List<SettingRow> SettingRows(WmiAdapter? hardware)
    {
        if (hardware == null)
            return [];
        var order = new[]
        {
            "Speed & duplex", "Jumbo frames", "2.4 GHz width", "5 GHz width",
            "802.11n/ac mode", "802.11a/b/g mode", "Preferred band"
        };
        return order
            .Where(label => hardware.Settings.TryGetValue(label, out var value) && !string.IsNullOrEmpty(value))
            .Select(label => new SettingRow(label, hardware.Settings[label]))
            .ToList();
    }

    static AdapterReport ToReport(Draft draft) => new()
    {
        Name = draft.Name,
        Description = draft.Description,
        Kind = draft.Kind,
        IsVirtual = draft.IsVirtual,
        IsUp = draft.IsUp,
        IsPrimary = draft.IsPrimary,
        InterfaceIndex = draft.Index,
        Mac = draft.Mac,
        IPv4 = draft.IPv4,
        PrefixLength = draft.Prefix,
        IPv6 = draft.IPv6,
        Gateway = draft.Gateway,
        Dns = draft.Dns,
        Dhcp = draft.Dhcp,
        Mtu = draft.Mtu,
        LinkSpeedBps = draft.LinkSpeedBps,
        LiveRxBytesPerSecond = draft.LiveRx,
        LiveTxBytesPerSecond = draft.LiveTx,
        DriverVersion = draft.DriverVersion,
        DriverDate = draft.DriverDate,
        NdisVersion = draft.Ndis,
        Pci = draft.Pci,
        Pcie = draft.Pcie,
        FullDuplex = draft.FullDuplex,
        Wifi = draft.Wifi,
        Capacity = draft.Capacity,
        Settings = draft.Settings
    };

    static void ApplyThroughput(List<Draft> drafts, Dictionary<string, (long Rx, long Tx)> before, Dictionary<string, (long Rx, long Tx)> after, double seconds)
    {
        foreach (var draft in drafts)
        {
            if (!before.TryGetValue(draft.Id, out var start) || !after.TryGetValue(draft.Id, out var end))
                continue;
            var rx = Math.Max(0, end.Rx - start.Rx);
            var tx = Math.Max(0, end.Tx - start.Tx);
            draft.LiveRx = (long)(rx / seconds);
            draft.LiveTx = (long)(tx / seconds);
        }
    }

    static Dictionary<string, (long Rx, long Tx)> ReadCounters()
    {
        var counters = new Dictionary<string, (long, long)>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                var stats = nic.GetIPStatistics();
                counters[nic.Id] = (stats.BytesReceived, stats.BytesSent);
            }
            catch
            {
                // This adapter does not expose counters.
            }
        }

        return counters;
    }

    static async Task<(string Ip, string Place)> TraceAsync(CancellationToken ct)
    {
        foreach (var url in new[] { "https://www.cloudflare.com/cdn-cgi/trace", "https://one.one.one.one/cdn-cgi/trace" })
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Seal/1.0");
                using var response = await http.GetAsync(url, ct);
                if (!response.IsSuccessStatusCode)
                    continue;
                var text = await response.Content.ReadAsStringAsync(ct);
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in text.Split('\n'))
                {
                    var split = line.IndexOf('=');
                    if (split <= 0)
                        continue;
                    map[line[..split].Trim()] = line[(split + 1)..].Trim();
                }

                if (!map.TryGetValue("ip", out var ip) || string.IsNullOrEmpty(ip))
                    continue;
                map.TryGetValue("colo", out var colo);
                map.TryGetValue("loc", out var loc);
                var place = string.Join(" · ", new[] { colo, loc }.Where(part => !string.IsNullOrWhiteSpace(part)));
                return (ip, place);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Try the next trace host.
            }
        }

        return ("", "");
    }

    static async Task<T> Guard<T>(Func<T> work, T fallback, List<string> warnings, string message, CancellationToken ct)
    {
        try
        {
            return await Task.Run(work, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            lock (warnings)
                warnings.Add(message + " " + Short(ex.Message));
            return fallback;
        }
    }

    static int PrefixOf(UnicastIPAddressInformation address)
    {
        if (address.PrefixLength is > 0 and <= 32)
            return address.PrefixLength;
        if (address.IPv4Mask == null)
            return 0;
        var bytes = address.IPv4Mask.GetAddressBytes();
        if (bytes.Length != 4)
            return 0;
        var mask = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes);
        var bits = 0;
        while (bits < 32 && (mask & 0x80000000) != 0)
        {
            bits++;
            mask <<= 1;
        }

        return bits;
    }

    static string First(string? preferred, string? fallback) =>
        !string.IsNullOrWhiteSpace(preferred) ? preferred : fallback ?? "";

    static string PrettyDate(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || DateTime.TryParse(text, out date))
            return date.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
        return text;
    }

    static bool Contains(string text, string value) => text.Contains(value, StringComparison.OrdinalIgnoreCase);

    static string Short(string message) => message.Length <= 160 ? message : message[..160];

    sealed class Draft
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Description { get; init; } = "";
        public string Kind { get; init; } = "";
        public bool IsVirtual { get; init; }
        public bool IsUp { get; init; }
        public bool IsPrimary { get; set; }
        public int Index { get; init; }
        public string Mac { get; init; } = "";
        public string IPv4 { get; init; } = "";
        public int Prefix { get; init; }
        public string IPv6 { get; init; } = "";
        public string Gateway { get; init; } = "";
        public string Dns { get; init; } = "";
        public bool Dhcp { get; init; }
        public int Mtu { get; init; }
        public long LinkSpeedBps { get; init; }
        public long LiveRx { get; set; }
        public long LiveTx { get; set; }
        public string DriverVersion { get; init; } = "";
        public string DriverDate { get; init; } = "";
        public string Ndis { get; init; } = "";
        public string Pci { get; init; } = "";
        public string Pcie { get; init; } = "";
        public bool? FullDuplex { get; init; }
        public WifiReport? Wifi { get; init; }
        public HardwareCapacity Capacity { get; init; } = new();
        public List<SettingRow> Settings { get; init; } = [];
    }
}

static class RouteProbe
{
    public static int? BestInterfaceTo(string ip)
    {
        try
        {
            var bytes = IPAddress.Parse(ip).GetAddressBytes();
            var dest = BitConverter.ToUInt32(bytes, 0);
            return GetBestInterface(dest, out var index) == 0 ? (int)index : null;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("iphlpapi.dll")]
    static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);
}

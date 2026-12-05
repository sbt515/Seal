using System.Text.Json.Serialization;

namespace Seal.Models;

public sealed record SettingRow(string Name, string Value);

public sealed record HardwareCapacity
{
    public double? MaxMbps { get; init; }
    public int? Streams { get; init; }
    public int? MaxChannelMhz { get; init; }
    public string Summary { get; init; } = "";
    public string Detail { get; init; } = "";
}

public sealed record WifiReport
{
    public string Ssid { get; init; } = "";
    public string Bssid { get; init; } = "";
    public string Radio { get; init; } = "";
    public string Auth { get; init; } = "";
    public string Cipher { get; init; } = "";
    public string Profile { get; init; } = "";
    public string Band { get; init; } = "";
    public string SupportedRadios { get; init; } = "";
    public string WidthEstimate { get; init; } = "";
    public int? Channel { get; init; }
    public int? SignalPercent { get; init; }
    public double? RxMbps { get; init; }
    public double? TxMbps { get; init; }

    public string SignalText => SignalPercent is int value ? $"{value}% · {SignalWord(value)}" : "—";

    public string SecurityLine =>
        string.IsNullOrEmpty(Auth) ? "—" : string.IsNullOrEmpty(Cipher) ? Auth : $"{Auth} · {Cipher}";

    public string RadioLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(Radio))
                parts.Add($"{Generation(Radio)} ({Radio})");
            if (!string.IsNullOrEmpty(Band))
                parts.Add(Band);
            if (Channel is int channel)
                parts.Add("channel " + channel);
            if (!string.IsNullOrEmpty(WidthEstimate))
                parts.Add(WidthEstimate);
            return parts.Count == 0 ? "—" : string.Join(" · ", parts);
        }
    }

    public static string SignalWord(int signal) => signal switch
    {
        >= 80 => "excellent",
        >= 65 => "good",
        >= 45 => "fair",
        _ => "weak"
    };

    public static string Generation(string radio) => radio switch
    {
        "802.11be" => "Wi-Fi 7",
        "802.11ax" => "Wi-Fi 6",
        "802.11ac" => "Wi-Fi 5",
        "802.11n" => "Wi-Fi 4",
        _ => radio
    };
}

public sealed record AdapterReport
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Kind { get; init; } = "";
    public bool IsVirtual { get; init; }
    public bool IsUp { get; init; }
    public bool IsPrimary { get; init; }
    public int InterfaceIndex { get; init; }
    public string Mac { get; init; } = "";
    public string IPv4 { get; init; } = "";
    public int PrefixLength { get; init; }
    public string IPv6 { get; init; } = "";
    public string Gateway { get; init; } = "";
    public string Dns { get; init; } = "";
    public bool Dhcp { get; init; }
    public int Mtu { get; init; }
    public long LinkSpeedBps { get; init; }
    public long LiveRxBytesPerSecond { get; init; }
    public long LiveTxBytesPerSecond { get; init; }
    public string DriverVersion { get; init; } = "";
    public string DriverDate { get; init; } = "";
    public string NdisVersion { get; init; } = "";
    public string Pci { get; init; } = "";
    public string Pcie { get; init; } = "";
    public bool? FullDuplex { get; init; }
    public WifiReport? Wifi { get; init; }
    public HardwareCapacity Capacity { get; init; } = new();
    public List<SettingRow> Settings { get; init; } = new();

    public bool HasSettings => Settings.Count > 0;

    public string AddressLine =>
        string.IsNullOrEmpty(IPv4) ? "No address" : PrefixLength > 0 ? $"{IPv4}/{PrefixLength}" : IPv4;

    public string GatewayText => string.IsNullOrEmpty(Gateway) ? "—" : Gateway;
    public string DnsText => string.IsNullOrEmpty(Dns) ? "—" : Dns;
    public string MacText => string.IsNullOrEmpty(Mac) ? "—" : Mac;

    public string StatusLabel => IsUp ? "Up" : Kind == "Ethernet" ? "No cable" : "Down";

    public string DhcpLabel => string.IsNullOrEmpty(IPv4) ? "—" : Dhcp ? "DHCP" : "Manual address";

    public string MtuLabel => Mtu > 0 ? Mtu.ToString() : "—";

    public string DriverLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(DriverVersion))
                parts.Add(DriverVersion);
            if (!string.IsNullOrEmpty(DriverDate))
                parts.Add(DriverDate);
            if (!string.IsNullOrEmpty(NdisVersion))
                parts.Add("NDIS " + NdisVersion);
            return parts.Count == 0 ? "—" : string.Join(" · ", parts);
        }
    }

    public double? LinkDownMbps
    {
        get
        {
            if (Wifi?.RxMbps is double rx && rx > 0)
                return rx;
            if (IsUp && LinkSpeedBps > 0)
                return LinkSpeedBps / 1_000_000.0;
            return null;
        }
    }

    public double? LinkUpMbps
    {
        get
        {
            if (Wifi?.TxMbps is double tx && tx > 0)
                return tx;
            return LinkDownMbps;
        }
    }

    public string LinkLine
    {
        get
        {
            if (LinkDownMbps is not double down)
                return "No link";
            if (Wifi != null && LinkUpMbps is double up && Math.Abs(down - up) > 1)
                return $"↓ {FormatMbps(down)}   ↑ {FormatMbps(up)}";
            var duplex = FullDuplex == true ? " full duplex" : "";
            return FormatMbps(down) + duplex;
        }
    }

    public string LiveLine
    {
        get
        {
            if (LiveRxBytesPerSecond < 10_000 && LiveTxBytesPerSecond < 10_000)
                return "Idle";
            return $"↓ {FormatRate(LiveRxBytesPerSecond)}   ↑ {FormatRate(LiveTxBytesPerSecond)}";
        }
    }

    public string PciLine
    {
        get
        {
            if (string.IsNullOrEmpty(Pci) && string.IsNullOrEmpty(Pcie))
                return "";
            if (string.IsNullOrEmpty(Pcie))
                return Pci;
            if (string.IsNullOrEmpty(Pci))
                return Pcie;
            return Pci + " · " + Pcie;
        }
    }

    static string FormatMbps(double mbps) => Services.Format.Mbps(mbps);
    static string FormatRate(long bytesPerSecond) => Services.Format.FromBytesPerSecond(bytesPerSecond);
}

public sealed record PingReport
{
    public string Target { get; init; } = "";
    public string Role { get; init; } = "";
    public int Sent { get; init; }
    public int Received { get; init; }
    public double? MinMs { get; init; }
    public double? AverageMs { get; init; }
    public double? MaxMs { get; init; }
    public double? JitterMs { get; init; }
    public string? Error { get; init; }

    public double LossPercent => Sent == 0 ? 0 : (Sent - Received) * 100.0 / Sent;
}

public sealed record NeighborReport
{
    public string Ip { get; init; } = "";
    public string Mac { get; init; } = "";
    public string Vendor { get; init; } = "—";
    public string HostName { get; init; } = "—";
    public string State { get; init; } = "";
    public string AdapterName { get; init; } = "";
    public bool IsGateway { get; init; }
    public bool IsRouter { get; init; }

    public string Role => IsGateway ? "Gateway" : IsRouter ? "Router" : "—";
}

public sealed record PortRow
{
    public string Protocol { get; init; } = "";
    public string Local { get; init; } = "";
    public string Remote { get; init; } = "";
    public string State { get; init; } = "";
    public string Process { get; init; } = "";
    public string Service { get; init; } = "—";
    public int Pid { get; init; }
    public string PidText => Pid <= 0 ? "—" : Pid.ToString();
}

public sealed record Finding(string Severity, string Title, string Detail);

public sealed record SpeedTestReport
{
    public double? DownloadMbps { get; init; }
    public double? UploadMbps { get; init; }
    public double? HttpLatencyMs { get; init; }
    public string Server { get; init; } = "";
    public string? Error { get; init; }
    public string? UploadNote { get; init; }
    public long DownBytes { get; init; }
    public long UpBytes { get; init; }
    public double DownSeconds { get; init; }
    public double UpSeconds { get; init; }
    public DateTime CompletedAt { get; init; }

    public string VolumeLine
    {
        get
        {
            var down = $"{Services.Format.Megabytes(DownBytes)} in {DownSeconds:0.0} s";
            if (UpBytes <= 0)
                return down;
            return $"{down}, upload {Services.Format.Megabytes(UpBytes)} in {UpSeconds:0.0} s";
        }
    }

    public string ResultLine
    {
        get
        {
            if (DownloadMbps is not double down)
                return "Not measured yet.";
            var up = UploadMbps is double value ? Services.Format.Mbps(value) : "—";
            return $"{Services.Format.Mbps(down)} down · {up} up";
        }
    }
}

public sealed record SpeedProgress(string Phase, double Mbps, long Bytes);

public sealed record MeterRow(string Label, string Value, double Ratio, string Kind, string Hint);

public sealed record HealthSnapshot
{
    public DateTime TakenAt { get; init; }
    public string Machine { get; init; } = "";
    public string PublicIp { get; init; } = "";
    public string PublicPlace { get; init; } = "";
    public List<AdapterReport> Adapters { get; init; } = new();
    public PingReport? RouterPing { get; init; }
    public PingReport? InternetPing { get; init; }
    public List<NeighborReport> Neighbors { get; init; } = new();
    public List<PortRow> Ports { get; init; } = new();
    public List<Finding> Findings { get; init; } = new();
    public List<string> Warnings { get; init; } = new();

    [JsonIgnore]
    public AdapterReport? Primary => Adapters.FirstOrDefault(adapter => adapter.IsPrimary);

    public int ListeningCount => Ports.Count(port => port.State == "Listen" && port.Protocol == "TCP");
    public int EstablishedCount => Ports.Count(port => port.State == "Established");
}

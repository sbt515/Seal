using System.Net;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Seal.Models;
using Seal.Services;

namespace Seal.ViewModels;

public partial class MainViewModel : ObservableObject
{
    readonly List<NeighborReport> _devices = [];
    CancellationTokenSource? _refreshCts;
    CancellationTokenSource? _speedCts;
    CancellationTokenSource? _scanCts;
    CancellationTokenSource? _namesCts;

    public MainViewModel()
    {
        MachineName = Environment.MachineName;
        OsLabel = OsInfo.Label();
    }

    public IReadOnlyList<string> Pages { get; } = ["Overview", "Adapters", "Speed", "Devices", "Ports"];
    public string MachineName { get; }
    public string OsLabel { get; }

    [ObservableProperty] private string selectedPage = "Overview";
    [ObservableProperty] private string statusLine = "Starting";
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool speedRunning;
    [ObservableProperty] private bool scanRunning;
    [ObservableProperty] private bool showExtra;
    [ObservableProperty] private bool showListening = true;
    [ObservableProperty] private bool showEstablished = true;
    [ObservableProperty] private bool showOtherTcp;
    [ObservableProperty] private bool showUdp;
    [ObservableProperty] private string portQuery = "";
    [ObservableProperty] private string deviceQuery = "";
    [ObservableProperty] private string speedStatus = "Not measured yet.";
    [ObservableProperty] private HealthSnapshot? snapshot;
    [ObservableProperty] private SpeedTestReport? speed;

    public IReadOnlyList<PortRow> VisiblePorts { get; private set; } = [];
    public IReadOnlyList<NeighborReport> VisibleDevices { get; private set; } = [];

    public string RefreshLabel => IsBusy ? "Checking…" : "Refresh";
    public string SpeedButtonLabel => SpeedRunning ? "Stop" : Speed?.DownloadMbps != null ? "Run again" : "Run speed test";
    public string ScanButtonLabel => ScanRunning ? "Stop" : "Scan subnet";
    public AdapterReport? Primary => Snapshot?.Primary;

    public string WindowTitle => InternetStatus switch
    {
        "Online" => "Seal — online",
        "Local only" => "Seal — local network only",
        "No internet" => "Seal — no internet",
        _ => "Seal"
    };

    public string InternetStatus
    {
        get
        {
            if (Snapshot == null)
                return "Checking";
            if (!string.IsNullOrEmpty(Snapshot.PublicIp) || Snapshot.InternetPing?.Received > 0)
                return "Online";
            if (Primary != null && (!string.IsNullOrEmpty(Primary.Gateway) || Snapshot.RouterPing?.Received > 0))
                return "Local only";
            return "No internet";
        }
    }

    public string PublicLine
    {
        get
        {
            if (Snapshot == null || string.IsNullOrEmpty(Snapshot.PublicIp))
                return "Public address not reached yet.";
            var place = string.IsNullOrEmpty(Snapshot.PublicPlace) ? "" : " · Cloudflare " + Snapshot.PublicPlace;
            return "Public address " + Snapshot.PublicIp + place;
        }
    }

    public string RouterPingHeadline => Snapshot?.RouterPing?.AverageMs is double value ? $"{value:0} ms" : "—";

    public string RouterPingDetail
    {
        get
        {
            var ping = Snapshot?.RouterPing;
            if (ping == null)
                return "No gateway to ping";
            if (ping.Received == 0)
                return "No reply from " + ping.Target;
            var jitter = ping.JitterMs is double value ? $" · jitter {value:0} ms" : "";
            return $"{ping.LossPercent:0}% loss{jitter}";
        }
    }

    public string InternetPingHeadline => Snapshot?.InternetPing?.AverageMs is double value ? $"{value:0} ms" : "—";

    public string InternetPingDetail
    {
        get
        {
            var ping = Snapshot?.InternetPing;
            if (ping == null)
                return "Not measured";
            if (ping.Received == 0)
                return "No reply from " + ping.Target;
            return $"to {ping.Target} · {ping.LossPercent:0}% loss";
        }
    }

    public string LinkHeadline
    {
        get
        {
            var primary = Primary;
            if (primary == null)
                return "—";
            if (primary.Wifi != null && primary.LinkDownMbps is double down && primary.LinkUpMbps is double up && Math.Abs(down - up) > 1 && down < 1000 && up < 1000)
                return $"{down:0} / {up:0}";
            return primary.LinkDownMbps is double single ? Format.Mbps(single) : "No link";
        }
    }

    public string LinkDetail
    {
        get
        {
            var primary = Primary;
            if (primary?.Wifi != null && primary.LinkDownMbps is < 1000 && primary.LinkUpMbps is < 1000)
                return "Down / up, to the router";
            return primary?.Wifi != null ? "To the router" : primary?.IsUp == true ? "Negotiated on the cable" : "Adapter is down";
        }
    }

    public string UsageHeadline
    {
        get
        {
            var primary = Primary;
            if (primary == null)
                return "—";
            if (primary.LiveRxBytesPerSecond < 10_000 && primary.LiveTxBytesPerSecond < 10_000)
                return "Idle";
            return Format.FromBytesPerSecond(Math.Max(primary.LiveRxBytesPerSecond, primary.LiveTxBytesPerSecond));
        }
    }

    public string UsageDetail
    {
        get
        {
            var primary = Primary;
            if (primary == null)
                return "";
            if (primary.LiveRxBytesPerSecond < 10_000 && primary.LiveTxBytesPerSecond < 10_000)
                return "Quiet during the check";
            return $"↓ {Format.FromBytesPerSecond(primary.LiveRxBytesPerSecond)}   ↑ {Format.FromBytesPerSecond(primary.LiveTxBytesPerSecond)}";
        }
    }

    public string RouterLine
    {
        get
        {
            var gateway = Primary?.Gateway;
            if (string.IsNullOrEmpty(gateway))
                return "—";
            var device = _devices.FirstOrDefault(item => item.Ip == gateway);
            if (device == null)
                return gateway;
            var vendor = device.Vendor == "—" ? "" : " · " + device.Vendor;
            return gateway + vendor + " · " + device.Mac;
        }
    }

    public IReadOnlyList<AdapterReport> VisibleAdapters =>
        (Snapshot?.Adapters ?? []).Where(adapter => ShowExtra || adapter.IsPrimary || (!adapter.IsVirtual && adapter.Kind != "Bluetooth")).ToList();

    public IReadOnlyList<AdapterReport> OtherAdapters => VisibleAdapters.Where(adapter => !adapter.IsPrimary).ToList();
    public bool HasOtherAdapters => OtherAdapters.Any();

    public string ExtraLabel
    {
        get
        {
            var hidden = Snapshot?.Adapters.Count(adapter => adapter.IsVirtual || adapter.Kind == "Bluetooth") ?? 0;
            return hidden == 0 ? "Show virtual adapters" : $"Show virtual and Bluetooth ({hidden})";
        }
    }

    public IReadOnlyList<Finding> AllFindings
    {
        get
        {
            var findings = Snapshot?.Findings ?? [];
            var speedFinding = HealthAnalyzer.SpeedFinding(Primary, Speed);
            if (speedFinding == null)
                return findings;
            if (findings.Count == 0)
                return [speedFinding];
            return findings.Take(1).Append(speedFinding).Concat(findings.Skip(1)).ToList();
        }
    }

    public IReadOnlyList<MeterRow> Meters
    {
        get
        {
            var primary = Primary;
            if (primary == null)
                return [];
            var rows = new List<(string Label, double? Mbps, string Kind, string Hint)>();
            if (primary.Capacity.MaxMbps is double max)
                rows.Add(("Hardware maximum", max, "hardware", primary.Capacity.Summary));

            var down = primary.LinkDownMbps;
            var up = primary.LinkUpMbps;
            if (primary.Wifi != null && down is double rx && up is double tx && Math.Abs(rx - tx) / Math.Max(rx, 1) > 0.15)
            {
                rows.Add(("Link to router, down", rx, "link", "Receive rate negotiated with the access point"));
                rows.Add(("Link to router, up", tx, "link", "Transmit rate negotiated with the access point"));
            }
            else if (down is double link)
            {
                rows.Add(("Link to router", link, "link", primary.Wifi != null ? "Negotiated with the access point" : "Negotiated on the cable"));
            }

            if (Speed?.DownloadMbps is double download)
                rows.Add(("Internet download", download, "internet", string.IsNullOrEmpty(Speed.Server) ? "Measured to Cloudflare" : "Measured to " + Speed.Server));
            if (Speed?.UploadMbps is double upload)
                rows.Add(("Internet upload", upload, "internet", "Measured to Cloudflare"));

            var top = rows.Where(row => row.Mbps is > 0).Select(row => row.Mbps!.Value).DefaultIfEmpty(1).Max();
            return rows.Select(row => new MeterRow(
                row.Label,
                row.Mbps is double value ? Format.Mbps(value) : "—",
                row.Mbps is double measured && measured > 0 ? Math.Max(0.02, measured / top) : 0,
                row.Kind,
                row.Hint)).ToList();
        }
    }

    public string SpeedNarrative
    {
        get
        {
            if (Speed?.DownloadMbps != null)
                return HealthAnalyzer.ExplainSpeed(Primary, Speed);
            if (!string.IsNullOrEmpty(Speed?.Error))
                return Speed.Error;
            return "Run a test to put a number on the internet path. It is a short transfer to Cloudflare, capped so it stays brief. The bars above it are the adapter maximum and the live link to the router.";
        }
    }

    public string HttpLatencyText => Speed?.HttpLatencyMs is double value ? $"{value:0} ms" : "—";
    public string SpeedServerText => string.IsNullOrEmpty(Speed?.Server) ? "Cloudflare" : Speed.Server;
    public string PortCountText => Snapshot == null ? "" : $"{Snapshot.ListeningCount} listening · {Snapshot.EstablishedCount} established · {VisiblePorts.Count} shown";
    public string DeviceCountText => VisibleDevices.Count == _devices.Count ? $"{_devices.Count} devices" : $"{VisibleDevices.Count} of {_devices.Count} devices";
    public bool HasNoPorts => Snapshot != null && VisiblePorts.Count == 0;
    public bool HasNoDevices => Snapshot != null && VisibleDevices.Count == 0;

    public void CancelAll()
    {
        _refreshCts?.Cancel();
        _speedCts?.Cancel();
        _scanCts?.Cancel();
        _namesCts?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    public async Task RefreshAsync()
    {
        if (IsBusy)
            return;
        _refreshCts?.Cancel();
        _refreshCts = new CancellationTokenSource();
        var token = _refreshCts.Token;
        IsBusy = true;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<string>(text => StatusLine = text);
        try
        {
            Snapshot = await NetworkCensus.CollectAsync(token, progress);
            StatusLine = $"Checked {DateTime.Now:t} · {watch.Elapsed.TotalSeconds:0.0} s";
        }
        catch (OperationCanceledException)
        {
            StatusLine = "Check cancelled.";
        }
        catch (Exception ex)
        {
            StatusLine = "Check failed. " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSpeed))]
    private async Task SpeedAsync()
    {
        if (SpeedRunning)
        {
            _speedCts?.Cancel();
            return;
        }

        await RunSpeedAsync(SpeedOptions.Standard);
    }

    public async Task RunSpeedAsync(SpeedOptions options)
    {
        if (SpeedRunning)
            return;
        _speedCts?.Cancel();
        _speedCts = new CancellationTokenSource();
        var token = _speedCts.Token;
        SpeedRunning = true;
        SpeedStatus = "Starting the test…";
        var progress = new Progress<SpeedProgress>(update =>
        {
            SpeedStatus = update.Mbps > 0.05
                ? $"{update.Phase}… {Format.Mbps(update.Mbps)}"
                : update.Phase + "…";
        });
        try
        {
            Speed = await SpeedTest.RunAsync(options, progress, token);
            SpeedStatus = Speed.ResultLine + " · " + Speed.VolumeLine;
        }
        catch (OperationCanceledException)
        {
            SpeedStatus = "Speed test stopped.";
        }
        catch (Exception ex)
        {
            SpeedStatus = "Speed test failed. " + ex.Message;
            Speed = new SpeedTestReport { Error = ex.Message, CompletedAt = DateTime.Now };
        }
        finally
        {
            SpeedRunning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        if (ScanRunning)
        {
            _scanCts?.Cancel();
            return;
        }

        var primary = Primary;
        if (primary == null || string.IsNullOrEmpty(primary.IPv4) || Snapshot == null)
            return;

        _scanCts = new CancellationTokenSource();
        var token = _scanCts.Token;
        ScanRunning = true;
        var progress = new Progress<string>(text => StatusLine = text);
        try
        {
            await SubnetScan.SweepAsync(primary.IPv4, primary.PrefixLength, progress, token);
            StatusLine = "Reading devices that answered…";
            var raw = await Task.Run(NeighborProbe.Read, token);
            var refs = Snapshot.Adapters.Select(adapter => new AdapterRef(adapter.Name, adapter.InterfaceIndex, adapter.IPv4)).ToList();
            var neighbors = NeighborProbe.Decorate(raw, refs, primary.Gateway, primary.InterfaceIndex);
            Snapshot = Snapshot with { Neighbors = neighbors };
            StatusLine = $"Scan finished · {neighbors.Count} devices";
        }
        catch (OperationCanceledException)
        {
            StatusLine = "Scan stopped.";
        }
        catch (Exception ex)
        {
            StatusLine = "Scan failed. " + ex.Message;
        }
        finally
        {
            ScanRunning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCopy))]
    private void CopySummary()
    {
        if (Snapshot == null)
            return;
        try
        {
            Clipboard.SetText(SummaryWriter.Write(Snapshot, Speed, OsLabel));
            StatusLine = "Summary copied.";
        }
        catch (Exception ex)
        {
            StatusLine = "Could not copy. " + ex.Message;
        }
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(RefreshLabel));
        RefreshCommand.NotifyCanExecuteChanged();
        SpeedCommand.NotifyCanExecuteChanged();
        ScanCommand.NotifyCanExecuteChanged();
    }

    partial void OnSpeedRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(SpeedButtonLabel));
        RefreshCommand.NotifyCanExecuteChanged();
        SpeedCommand.NotifyCanExecuteChanged();
        ScanCommand.NotifyCanExecuteChanged();
    }

    partial void OnScanRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(ScanButtonLabel));
        RefreshCommand.NotifyCanExecuteChanged();
        SpeedCommand.NotifyCanExecuteChanged();
        ScanCommand.NotifyCanExecuteChanged();
    }

    partial void OnSpeedChanged(SpeedTestReport? value)
    {
        OnPropertyChanged(nameof(SpeedButtonLabel));
        NotifyLook();
    }

    partial void OnShowExtraChanged(bool value)
    {
        OnPropertyChanged(nameof(VisibleAdapters));
        OnPropertyChanged(nameof(OtherAdapters));
        OnPropertyChanged(nameof(HasOtherAdapters));
    }

    partial void OnPortQueryChanged(string value) => RebuildPorts();
    partial void OnShowListeningChanged(bool value) => RebuildPorts();
    partial void OnShowEstablishedChanged(bool value) => RebuildPorts();
    partial void OnShowOtherTcpChanged(bool value) => RebuildPorts();
    partial void OnShowUdpChanged(bool value) => RebuildPorts();
    partial void OnDeviceQueryChanged(string value) => RebuildDevices();

    partial void OnSnapshotChanged(HealthSnapshot? value)
    {
        _namesCts?.Cancel();
        _devices.Clear();
        if (value != null)
            _devices.AddRange(value.Neighbors);
        RebuildPorts();
        RebuildDevices();
        NotifyLook();
        CopySummaryCommand.NotifyCanExecuteChanged();
        SpeedCommand.NotifyCanExecuteChanged();
        ScanCommand.NotifyCanExecuteChanged();
        if (value != null)
            _ = ResolveNamesAsync();
    }

    void NotifyLook()
    {
        foreach (var name in new[]
        {
            nameof(Primary), nameof(AllFindings), nameof(VisibleAdapters), nameof(OtherAdapters), nameof(HasOtherAdapters),
            nameof(InternetStatus), nameof(WindowTitle), nameof(PublicLine), nameof(RouterPingHeadline), nameof(RouterPingDetail),
            nameof(InternetPingHeadline), nameof(InternetPingDetail), nameof(LinkHeadline), nameof(LinkDetail),
            nameof(UsageHeadline), nameof(UsageDetail), nameof(RouterLine), nameof(ExtraLabel), nameof(Meters),
            nameof(SpeedNarrative), nameof(HttpLatencyText), nameof(SpeedServerText), nameof(HasNoPorts), nameof(HasNoDevices)
        })
            OnPropertyChanged(name);
    }

    void RebuildPorts()
    {
        var query = PortQuery.Trim();
        VisiblePorts = (Snapshot?.Ports ?? [])
            .Where(port => MatchesPort(port) && MatchesQuery(query, port.Protocol, port.Local, port.Remote, port.State, port.Process, port.Service, port.PidText))
            .OrderBy(port => port.State == "Listen" ? 0 : port.State == "Established" ? 1 : 2)
            .ThenBy(port => port.Protocol)
            .ThenBy(port => port.Process)
            .ToList();
        OnPropertyChanged(nameof(VisiblePorts));
        OnPropertyChanged(nameof(PortCountText));
        OnPropertyChanged(nameof(HasNoPorts));
    }

    bool MatchesPort(PortRow port)
    {
        if (port.Protocol == "UDP")
            return ShowUdp;
        return port.State switch
        {
            "Listen" => ShowListening,
            "Established" => ShowEstablished,
            _ => ShowOtherTcp
        };
    }

    void RebuildDevices()
    {
        var query = DeviceQuery.Trim();
        VisibleDevices = _devices
            .Where(device => MatchesQuery(query, device.Ip, device.Mac, device.Vendor, device.HostName, device.AdapterName, device.State, device.Role))
            .ToList();
        OnPropertyChanged(nameof(VisibleDevices));
        OnPropertyChanged(nameof(DeviceCountText));
        OnPropertyChanged(nameof(HasNoDevices));
        OnPropertyChanged(nameof(RouterLine));
    }

    static bool MatchesQuery(string query, params string[] fields)
    {
        if (query.Length == 0)
            return true;
        return fields.Any(field => field.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    async Task ResolveNamesAsync()
    {
        _namesCts?.Cancel();
        var cts = new CancellationTokenSource();
        _namesCts = cts;
        var targets = _devices.Where(device => device.State is "Reachable" or "Permanent" or "Stale").Take(40).Select(device => device.Ip).ToList();
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        using var gate = new SemaphoreSlim(8);
        try
        {
            await Task.WhenAll(targets.Select(async ip =>
            {
                await gate.WaitAsync(cts.Token);
                try
                {
                    var host = await LookupHostAsync(ip, cts.Token);
                    if (!string.IsNullOrEmpty(host))
                    {
                        lock (found)
                            found[ip] = host;
                    }
                }
                catch (OperationCanceledException)
                {
                    // The next check replaced this lookup.
                }
                finally
                {
                    gate.Release();
                }
            }));
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cts.IsCancellationRequested)
            return;

        var changed = false;
        for (var index = 0; index < _devices.Count; index++)
        {
            if (found.TryGetValue(_devices[index].Ip, out var host))
            {
                _devices[index] = _devices[index] with { HostName = host };
                changed = true;
            }
        }

        if (changed)
            RebuildDevices();
    }

    static async Task<string?> LookupHostAsync(string ip, CancellationToken ct)
    {
        try
        {
            var lookup = Dns.GetHostEntryAsync(ip);
            var finished = await Task.WhenAny(lookup, Task.Delay(700, ct));
            if (finished != lookup)
                return null;
            var entry = await lookup;
            var name = entry.HostName?.Trim().TrimEnd('.');
            if (string.IsNullOrEmpty(name) || name == ip)
                return null;
            return name;
        }
        catch
        {
            return null;
        }
    }

    bool CanRefresh() => !IsBusy && !SpeedRunning && !ScanRunning;
    bool CanSpeed() => !IsBusy && !ScanRunning && (SpeedRunning || Snapshot != null);
    bool CanScan() => !IsBusy && !SpeedRunning && (ScanRunning || !string.IsNullOrEmpty(Primary?.IPv4));
    bool CanCopy() => Snapshot != null;
}

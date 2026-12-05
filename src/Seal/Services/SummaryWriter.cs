using Seal.Models;

namespace Seal.Services;

public static class SummaryWriter
{
    public static string Write(HealthSnapshot snapshot, SpeedTestReport? speed, string os)
    {
        var lines = new List<string>
        {
            "Seal network health",
            $"Machine: {snapshot.Machine}",
            $"When: {snapshot.TakenAt:dd MMM yyyy HH:mm}",
            $"Windows: {os}",
            ""
        };

        if (!string.IsNullOrEmpty(snapshot.PublicIp))
        {
            var place = string.IsNullOrEmpty(snapshot.PublicPlace) ? "" : $" · {snapshot.PublicPlace}";
            lines.Add($"Public address: {snapshot.PublicIp}{place}");
            lines.Add("");
        }

        var primary = snapshot.Primary;
        if (primary == null)
        {
            lines.Add("No active network path.");
        }
        else
        {
            lines.Add($"Active adapter: {primary.Kind} · {primary.Name} · {primary.StatusLabel}");
            lines.Add($"  Hardware: {primary.Description}");
            lines.Add($"  Capability: {primary.Capacity.Summary}");
            lines.Add($"  {primary.Capacity.Detail}");
            lines.Add($"  Address: {primary.AddressLine}");
            if (!string.IsNullOrEmpty(primary.IPv6))
                lines.Add($"  IPv6: {primary.IPv6}");
            lines.Add($"  Router: {(string.IsNullOrEmpty(primary.Gateway) ? "—" : primary.Gateway)}");
            lines.Add($"  DNS: {(string.IsNullOrEmpty(primary.Dns) ? "—" : primary.Dns)}");
            lines.Add($"  MAC: {(string.IsNullOrEmpty(primary.Mac) ? "—" : primary.Mac)}");
            lines.Add($"  Driver: {primary.DriverLine}");
            if (!string.IsNullOrEmpty(primary.PciLine))
                lines.Add($"  Bus: {primary.PciLine}");
            if (primary.Wifi != null)
            {
                var wifi = primary.Wifi;
                if (!string.IsNullOrEmpty(wifi.Ssid))
                    lines.Add($"  Network: {wifi.Ssid}");
                lines.Add($"  Radio: {wifi.RadioLine}");
                lines.Add($"  Signal: {wifi.SignalText}");
                lines.Add($"  Security: {wifi.SecurityLine}");
                if (!string.IsNullOrEmpty(wifi.Bssid))
                    lines.Add($"  Access point: {wifi.Bssid}");
                if (!string.IsNullOrEmpty(wifi.SupportedRadios))
                    lines.Add($"  Radios supported: {wifi.SupportedRadios}");
            }

            lines.Add($"  Link to router: {primary.LinkLine}");
            lines.Add($"  In use during the check: {primary.LiveLine}");
        }

        lines.Add("");
        lines.Add(PingLine("Router ping", snapshot.RouterPing));
        lines.Add(PingLine("Internet ping", snapshot.InternetPing));
        lines.Add("");
        if (speed?.DownloadMbps is double)
        {
            lines.Add("Speed test: " + HealthAnalyzer.ExplainSpeed(primary, speed));
        }
        else
        {
            lines.Add("Speed test: not run. The link speed above is the rate to the router, which is separate from the internet plan.");
        }

        lines.Add("");
        lines.Add("Notes:");
        var notes = snapshot.Findings.ToList();
        var speedNote = HealthAnalyzer.SpeedFinding(primary, speed);
        if (speedNote != null)
            notes.Insert(Math.Min(1, notes.Count), speedNote);
        if (notes.Count == 0)
            lines.Add("  None.");
        foreach (var finding in notes)
            lines.Add($"  [{finding.Severity}] {finding.Title} — {finding.Detail}");

        var others = snapshot.Adapters.Where(adapter => adapter != primary && !adapter.IsVirtual && adapter.Kind != "Bluetooth").ToList();
        if (others.Count > 0)
        {
            lines.Add("");
            lines.Add("Other adapters:");
            foreach (var adapter in others)
                lines.Add($"  {adapter.Kind} · {adapter.StatusLabel} · {adapter.Description} · {adapter.LinkLine} · {adapter.Capacity.Summary}");
        }

        lines.Add("");
        lines.Add($"Listening TCP ports: {snapshot.ListeningCount}");
        foreach (var port in snapshot.Ports.Where(port => port.Protocol == "TCP" && port.State == "Listen").Take(15))
        {
            var service = port.Service == "—" ? "" : "  " + port.Service;
            lines.Add($"  {port.Local}  {port.Process}  pid {port.PidText}{service}");
        }

        if (snapshot.ListeningCount > 15)
            lines.Add($"  … {snapshot.ListeningCount - 15} more listening ports are in the Ports page.");
        lines.Add($"Established connections: {snapshot.EstablishedCount}");

        lines.Add("");
        lines.Add($"Devices seen on the local network: {snapshot.Neighbors.Count}");
        foreach (var device in snapshot.Neighbors.Take(20))
        {
            var role = device.IsGateway ? " gateway" : device.IsRouter ? " router" : "";
            var host = device.HostName == "—" ? "" : "  " + device.HostName;
            lines.Add($"  {device.Ip}  {device.Mac}  {device.Vendor}  {device.State}{role}{host}");
        }

        if (snapshot.Neighbors.Count > 20)
            lines.Add($"  … {snapshot.Neighbors.Count - 20} more devices are in the Devices page.");

        return string.Join(Environment.NewLine, lines).TrimEnd() + Environment.NewLine;
    }

    static string PingLine(string label, PingReport? ping)
    {
        if (ping == null)
            return $"{label}: not measured";
        if (ping.Received == 0)
            return $"{label}: no reply from {ping.Target}";
        var jitter = ping.JitterMs is double value ? $", jitter {value:0} ms" : "";
        return $"{label}: {ping.AverageMs:0} ms average to {ping.Target} (min {ping.MinMs:0}, max {ping.MaxMs:0}{jitter}, {ping.LossPercent:0}% loss)";
    }
}

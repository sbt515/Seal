using Seal.Models;

namespace Seal.Services;

public static class HealthAnalyzer
{
    public static List<Finding> Analyze(
        IReadOnlyList<AdapterReport> adapters,
        AdapterReport? primary,
        PingReport? router,
        PingReport? internet,
        string publicIp,
        IReadOnlyList<string> warnings)
    {
        var findings = new List<Finding>();
        var online = !string.IsNullOrEmpty(publicIp) || internet?.Received > 0;
        var local = !online && primary != null && (!string.IsNullOrEmpty(primary.Gateway) || router?.Received > 0);
        findings.Add(Lead(primary, online, local));

        if (primary?.LinkDownMbps is double down)
            findings.Add(LinkFinding(primary, down));

        if (primary?.Wifi?.SignalPercent is int signal && signal < 45)
        {
            findings.Add(new Finding("warn", "The Wi-Fi signal is weak",
                $"{signal}%. Speeds and latency will stay limited until this PC is closer to the access point, or a cable is used."));
        }
        else if (primary?.Wifi?.SignalPercent is int fair && fair < 65)
        {
            findings.Add(new Finding("info", "The Wi-Fi signal is fair",
                $"{fair}%. The link can still work, and this is a likely reason it sits below the adapter maximum."));
        }

        if (router?.AverageMs is double routerMs)
        {
            if (router.LossPercent >= 20)
            {
                findings.Add(new Finding("bad", "The router is dropping replies",
                    $"{router.LossPercent:0}% of pings to {router.Target} were lost. The replies that arrived averaged {routerMs:0} ms."));
            }
            else if (router.LossPercent >= 1)
            {
                findings.Add(new Finding("warn", "A few packets to the router were lost",
                    $"{router.LossPercent:0}% loss across {router.Sent} pings. Average reply {routerMs:0} ms."));
            }
            else if (primary?.Kind == "Wi-Fi" && routerMs > 40)
            {
                findings.Add(new Finding("warn", "Latency to the router is high",
                    $"{routerMs:0} ms average. That delay is on the local link, before traffic leaves the house. A cable is usually under 5 ms."));
            }
            else if (primary?.Kind == "Ethernet" && routerMs > 10)
            {
                findings.Add(new Finding("warn", "Latency on the cable is high",
                    $"{routerMs:0} ms average to the router. A healthy Ethernet hop is usually only a few milliseconds."));
            }

            if (router.JitterMs is double jitter && jitter > 25 && primary?.Wifi != null && router.LossPercent < 20)
            {
                findings.Add(new Finding("warn", "Wi-Fi latency is jumpy",
                    $"Jitter to the router is {jitter:0} ms. Calls and games feel this more than the speed number shows."));
            }
        }

        if (internet?.AverageMs is double netMs && router?.AverageMs is double localMs && netMs > localMs + 80 && netMs > 120)
        {
            findings.Add(new Finding("info", "Most of the delay is past the router",
                $"The router answers in {localMs:0} ms. {internet.Target} answers in {netMs:0} ms. The extra time is on the internet path."));
        }

        if (online && internet is { Received: 0 } && !string.IsNullOrEmpty(publicIp))
        {
            findings.Add(new Finding("info", "Internet ping got no reply",
                "Web traffic still works, so the path is up. ICMP along the way may be blocked."));
        }

        foreach (var adapter in adapters.Where(item => item.Kind == "Ethernet" && item.IsUp && !item.IsVirtual))
        {
            if (adapter.Capacity.MaxMbps is >= 1000 && adapter.LinkDownMbps is > 0 and <= 100)
            {
                findings.Add(new Finding("warn", "Ethernet linked slowly",
                    $"{adapter.Description} negotiated {Format.Mbps(adapter.LinkDownMbps.Value)}. The adapter can do {Format.Mbps(adapter.Capacity.MaxMbps.Value)}. Check the cable and the port on the router."));
            }
        }

        if (primary?.Kind == "Wi-Fi")
        {
            var idle = adapters.FirstOrDefault(item => item.Kind == "Ethernet" && !item.IsUp && !item.IsVirtual);
            if (idle != null)
            {
                var capable = idle.Capacity.MaxMbps is double max ? $" It can do {Format.Mbps(max)} once a cable is connected." : "";
                findings.Add(new Finding("info", "A wired adapter is free", $"{idle.Description} has no cable.{capable}"));
            }
        }

        if (warnings.Count > 0)
            findings.Add(new Finding("info", "Some details were skipped", string.Join(" ", warnings.Distinct().Take(3))));

        return findings;
    }

    public static Finding? SpeedFinding(AdapterReport? primary, SpeedTestReport? speed)
    {
        if (speed?.DownloadMbps is not double)
        {
            if (!string.IsNullOrEmpty(speed?.Error))
                return new Finding("warn", "Speed test did not finish", speed.Error);
            return null;
        }

        return new Finding("info", "Internet test", ExplainSpeed(primary, speed));
    }

    public static string ExplainSpeed(AdapterReport? primary, SpeedTestReport speed)
    {
        if (speed.DownloadMbps is not double down)
            return speed.Error ?? "";

        var up = speed.UploadMbps is double upload ? $" and {Format.Mbps(upload)} up" : "";
        var measured = $"A short test to {speed.Server} moved {Format.Mbps(down)} down{up} ({speed.VolumeLine}).";
        if (!string.IsNullOrEmpty(speed.UploadNote))
            measured += " " + speed.UploadNote;

        if (primary?.LinkDownMbps is not double link || link <= 0)
            return measured;

        var ratio = down / link;
        var judgment = ratio >= 0.75
            ? $"That fills most of the {Format.Mbps(link)} link to the router, so the connection between this PC and the router is the ceiling."
            : ratio >= 0.4
                ? $"That sits in the same range as the {Format.Mbps(link)} link to the router."
                : $"The link to the router is {Format.Mbps(link)}, which is faster than this test. The internet plan, or the path past the router, is the ceiling.";

        var hardware = "";
        if (primary.Capacity.MaxMbps is double max && link < max * 0.6)
            hardware = $" The adapter itself can go up to about {Format.Mbps(max)} when the router and the signal allow it.";

        return measured + " " + judgment + hardware;
    }

    static Finding Lead(AdapterReport? primary, bool online, bool local)
    {
        if (primary == null || (!online && !local))
        {
            return new Finding("bad", "No network path",
                "None of the adapters on this PC have a working route to a router or the internet.");
        }

        var where = primary.Wifi is { Ssid.Length: > 0 } wifi
            ? $"Wi-Fi network “{wifi.Ssid}”"
            : $"{primary.Kind} ({primary.Description})";
        var detail = online
            ? $"This PC is online through {where}. "
            : $"This PC is on the local network through {where}. The internet checks did not answer. ";
        if (primary.Wifi != null)
            detail += $"{primary.Wifi.RadioLine}. Signal {primary.Wifi.SignalText}. ";
        detail += $"Address {primary.AddressLine}";
        if (!string.IsNullOrEmpty(primary.Gateway))
            detail += $", router {primary.Gateway}";
        detail += ".";
        return new Finding(online ? "good" : "warn", online ? "Online" : "Local network only", detail);
    }

    static Finding LinkFinding(AdapterReport primary, double down)
    {
        var up = primary.LinkUpMbps;
        var linkText = up is double tx && Math.Abs(tx - down) > 1
            ? $"{Format.Mbps(down)} down and {Format.Mbps(tx)} up"
            : Format.Mbps(down);

        if (primary.Capacity.MaxMbps is not double hardware || hardware <= 0)
        {
            var where = primary.Wifi != null ? "to the access point" : "on the cable";
            return new Finding("info", "Link to the router", $"The connection {where} is {linkText}.");
        }

        if (down / hardware >= 0.75)
        {
            return new Finding("good", "The link matches this adapter",
                $"The connection to the router is {linkText}. That lines up with the adapter maximum of {Format.Mbps(hardware)}.");
        }

        return new Finding("info", "The router link is below the adapter maximum",
            $"The connection to the router is {linkText}. This adapter can do about {Format.Mbps(hardware)} when the router offers its widest channel and a strong signal.");
    }
}

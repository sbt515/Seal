using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Seal.Services;

public sealed class WifiSnapshot
{
    public Dictionary<string, WifiIface> Interfaces { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, WifiDriver> Drivers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? Warning { get; init; }

    public static WifiSnapshot Empty { get; } = new();
}

public sealed class WifiIface
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Ssid { get; init; } = "";
    public string Bssid { get; init; } = "";
    public string Radio { get; init; } = "";
    public string Auth { get; init; } = "";
    public string Cipher { get; init; } = "";
    public string Profile { get; init; } = "";
    public string State { get; init; } = "";
    public string Band { get; init; } = "";
    public int? Channel { get; init; }
    public int? SignalPercent { get; init; }
    public double? RxMbps { get; init; }
    public double? TxMbps { get; init; }
}

public sealed class WifiDriver
{
    public string RadioTypes { get; init; } = "";
    public string Vendor { get; init; } = "";
    public string Version { get; init; } = "";
    public string Date { get; init; } = "";
}

public static class WifiProbe
{
    public static WifiSnapshot Read()
    {
        try
        {
            var interfaces = Run("netsh", "wlan show interfaces");
            var drivers = Run("netsh", "wlan show drivers");
            var snapshot = new WifiSnapshot();
            foreach (var block in Blocks(interfaces, "Name"))
            {
                var name = Value(block, "Name");
                if (string.IsNullOrEmpty(name))
                    continue;
                var channel = IntValue(block, "Channel");
                var radio = Value(block, "Radio type");
                snapshot.Interfaces[name] = new WifiIface
                {
                    Name = name,
                    Description = Value(block, "Description"),
                    Ssid = Value(block, "SSID"),
                    Bssid = Value(block, "BSSID").ToUpperInvariant(),
                    Radio = radio,
                    Auth = Value(block, "Authentication"),
                    Cipher = Value(block, "Cipher"),
                    Profile = Value(block, "Profile"),
                    State = Value(block, "State"),
                    Channel = channel,
                    SignalPercent = Percent(Value(block, "Signal")),
                    RxMbps = DoubleValue(block, "Receive rate (Mbps)"),
                    TxMbps = DoubleValue(block, "Transmit rate (Mbps)"),
                    Band = Band(Value(block, "Band"), channel, radio)
                };
            }

            foreach (var block in Blocks(drivers, "Interface name"))
            {
                var name = Value(block, "Interface name");
                if (string.IsNullOrEmpty(name))
                    continue;
                snapshot.Drivers[name] = new WifiDriver
                {
                    RadioTypes = Value(block, "Radio types supported"),
                    Vendor = Value(block, "Vendor"),
                    Version = Value(block, "Version"),
                    Date = Value(block, "Date")
                };
            }

            return snapshot;
        }
        catch (Exception ex)
        {
            return new WifiSnapshot { Warning = "Wi-Fi details could not be read. " + Trim(ex.Message) };
        }
    }

    static string Band(string reported, int? channel, string radio)
    {
        if (!string.IsNullOrWhiteSpace(reported))
            return reported;
        if (channel is not int value)
            return "";
        if (value <= 14)
            return radio is "802.11ax" or "802.11be" ? "2.4 GHz" : "2.4 GHz";
        return "5 GHz";
    }

    static List<Dictionary<string, string>> Blocks(string text, string startKey)
    {
        var blocks = new List<Dictionary<string, string>>();
        Dictionary<string, string>? current = null;
        foreach (var raw in text.Split(["\r\n", "\n"], StringSplitOptions.None))
        {
            var line = raw.TrimEnd();
            var index = line.IndexOf(':');
            if (index <= 0)
                continue;
            var key = line[..index].Trim();
            var value = line[(index + 1)..].Trim();
            if (key.Length == 0 || key.Length > 48)
                continue;
            if (key.Equals(startKey, StringComparison.OrdinalIgnoreCase))
            {
                current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                blocks.Add(current);
            }

            if (current == null || current.ContainsKey(key))
                continue;
            current[key] = value;
        }

        return blocks;
    }

    static string Value(Dictionary<string, string> block, string key) =>
        block.TryGetValue(key, out var value) ? value : "";

    static int? IntValue(Dictionary<string, string> block, string key)
    {
        var match = System.Text.RegularExpressions.Regex.Match(Value(block, key), @"\d+");
        return match.Success && int.TryParse(match.Value, out var number) ? number : null;
    }

    static int? Percent(string text)
    {
        var match = System.Text.RegularExpressions.Regex.Match(text, @"\d+");
        return match.Success && int.TryParse(match.Value, out var number) ? number : null;
    }

    static double? DoubleValue(Dictionary<string, string> block, string key)
    {
        var text = Value(block, key);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    static string Run(string file, string args)
    {
        var encoding = Oem();
        var start = new ProcessStartInfo(file, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start " + file);
        var output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(8000))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }

        return output;
    }

    static Encoding Oem()
    {
        try
        {
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    static string Trim(string message) => message.Length <= 160 ? message : message[..160];
}

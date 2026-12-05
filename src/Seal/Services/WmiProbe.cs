using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;

namespace Seal.Services;

public sealed class WmiAdapter
{
    public string Name { get; init; } = "";
    public bool? Virtual { get; set; }
    public bool? Hardware { get; set; }
    public bool? FullDuplex { get; set; }
    public int? NdisMedium { get; set; }
    public string DriverVersion { get; set; } = "";
    public string DriverDate { get; set; } = "";
    public string DriverInfo { get; set; } = "";
    public string NdisVersion { get; set; } = "";
    public string Pci { get; set; } = "";
    public string Pcie { get; set; } = "";
    public Dictionary<string, string> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class WmiSnapshot
{
    public Dictionary<string, WmiAdapter> Adapters { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Warnings { get; } = new();
}

public static class WmiProbe
{
    static readonly Dictionary<string, string> SettingLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["*SpeedDuplex"] = "Speed & duplex",
        ["*JumboPacket"] = "Jumbo frames",
        ["ChannelWidth24"] = "2.4 GHz width",
        ["ChannelWidth52"] = "5 GHz width",
        ["IEEE11nMode"] = "802.11n/ac mode",
        ["WirelessMode"] = "802.11a/b/g mode",
        ["RoamingPreferredBandType"] = "Preferred band"
    };

    public static WmiSnapshot Read()
    {
        var snapshot = new WmiSnapshot();
        ReadAdapters(snapshot);
        ReadHardware(snapshot);
        ReadSettings(snapshot);
        return snapshot;
    }

    static void ReadAdapters(WmiSnapshot snapshot)
    {
        try
        {
            foreach (var item in Query("MSFT_NetAdapter"))
            {
                using (item)
                {
                    var name = Text(item, "Name");
                    if (string.IsNullOrEmpty(name))
                        continue;
                    var adapter = snapshot.Adapters.TryGetValue(name, out var existing) ? existing : new WmiAdapter { Name = name };
                    adapter.Virtual = Bool(item, "Virtual");
                    adapter.Hardware = Bool(item, "HardwareInterface");
                    adapter.FullDuplex = Bool(item, "FullDuplex");
                    adapter.NdisMedium = Int(item, "NdisPhysicalMedium");
                    adapter.DriverVersion = Text(item, "DriverVersion");
                    adapter.DriverInfo = Text(item, "DriverInformation");
                    adapter.DriverDate = DateText(Get(item, "DriverDate"));
                    if (string.IsNullOrEmpty(adapter.DriverDate))
                        adapter.DriverDate = DateFromInfo(adapter.DriverInfo);
                    adapter.NdisVersion = Ndis(adapter.DriverInfo);
                    snapshot.Adapters[name] = adapter;
                }
            }
        }
        catch (Exception ex)
        {
            snapshot.Warnings.Add("Adapter driver details were incomplete. " + Short(ex.Message));
        }
    }

    static void ReadHardware(WmiSnapshot snapshot)
    {
        try
        {
            foreach (var item in Query("MSFT_NetAdapterHardwareInfoSettingData"))
            {
                using (item)
                {
                    var name = Text(item, "Name");
                    if (string.IsNullOrEmpty(name))
                        continue;
                    if (!snapshot.Adapters.TryGetValue(name, out var adapter))
                    {
                        adapter = new WmiAdapter { Name = name };
                        snapshot.Adapters[name] = adapter;
                    }

                    var bus = Int(item, "BusNumber");
                    var device = Int(item, "DeviceNumber");
                    var function = Int(item, "FunctionNumber");
                    if (bus is int && device is int && function is int)
                        adapter.Pci = $"PCI bus {bus}, device {device}, function {function}";

                    var speed = PcieSpeed(Get(item, "PciExpressCurrentLinkSpeed"));
                    var width = Int(item, "PciExpressCurrentLinkWidth");
                    var maxSpeed = PcieSpeed(Get(item, "PciExpressMaxLinkSpeed"));
                    var maxWidth = Int(item, "PciExpressMaxLinkWidth");
                    if (width is > 0)
                    {
                        adapter.Pcie = string.IsNullOrEmpty(speed) ? $"PCIe x{width}" : $"PCIe {speed} x{width}";
                        if (maxWidth is > 0 && (maxWidth != width || (!string.IsNullOrEmpty(maxSpeed) && maxSpeed != speed)))
                        {
                            adapter.Pcie += string.IsNullOrEmpty(maxSpeed)
                                ? $" (hardware max x{maxWidth})"
                                : $" (hardware max {maxSpeed} x{maxWidth})";
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            snapshot.Warnings.Add("Hardware bus details were incomplete. " + Short(ex.Message));
        }
    }

    static void ReadSettings(WmiSnapshot snapshot)
    {
        try
        {
            foreach (var item in Query("MSFT_NetAdapterAdvancedPropertySettingData"))
            {
                using (item)
                {
                    var keyword = Text(item, "RegistryKeyword");
                    if (!SettingLabels.TryGetValue(keyword, out var label))
                        continue;
                    var display = Clean(Text(item, "DisplayValue"));
                    if (string.IsNullOrEmpty(display))
                        continue;
                    var name = Text(item, "Name");
                    if (string.IsNullOrEmpty(name))
                        continue;
                    if (!snapshot.Adapters.TryGetValue(name, out var adapter))
                    {
                        adapter = new WmiAdapter { Name = name };
                        snapshot.Adapters[name] = adapter;
                    }

                    adapter.Settings[label] = display;
                }
            }
        }
        catch (Exception ex)
        {
            snapshot.Warnings.Add("Adapter settings were incomplete. " + Short(ex.Message));
        }
    }

    static IEnumerable<ManagementObject> Query(string className)
    {
        using var searcher = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT * FROM " + className);
        searcher.Options.Timeout = TimeSpan.FromSeconds(12);
        using var collection = searcher.Get();
        foreach (ManagementObject item in collection)
            yield return item;
    }

    static object? Get(ManagementBaseObject item, string name)
    {
        try { return item.Properties[name]?.Value; }
        catch { return null; }
    }

    static string Text(ManagementBaseObject item, string name) => Get(item, name)?.ToString()?.Trim() ?? "";

    static bool? Bool(ManagementBaseObject item, string name) => Get(item, name) switch
    {
        bool value => value,
        string text when bool.TryParse(text, out var value) => value,
        _ => null
    };

    static int? Int(ManagementBaseObject item, string name)
    {
        try
        {
            var value = Get(item, name);
            return value == null ? null : Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }
        catch
        {
            return null;
        }
    }

    static string DateText(object? value)
    {
        if (value is DateTime date)
            return date.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
        var text = value?.ToString() ?? "";
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return parsed.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
        if (text.Length >= 8 && text[..8].All(char.IsDigit) &&
            DateTime.TryParseExact(text[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var compact))
            return compact.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
        return "";
    }

    static string DateFromInfo(string info)
    {
        var match = Regex.Match(info, @"Driver Date\s+(\d{4}-\d{2}-\d{2})");
        return match.Success && DateTime.TryParse(match.Groups[1].Value, out var date)
            ? date.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)
            : "";
    }

    static string Ndis(string info)
    {
        var match = Regex.Match(info, @"NDIS\s+([0-9.]+)");
        return match.Success ? match.Groups[1].Value : "";
    }

    static string Clean(string value) => Regex.Replace(value, @"^\d+\.\s+", "");

    static string PcieSpeed(object? value)
    {
        if (value == null)
            return "";
        var text = value.ToString()?.Trim() ?? "";
        if (text.Contains("GT", StringComparison.OrdinalIgnoreCase))
            return text;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
            return "";
        return code switch
        {
            1 => "2.5 GT/s",
            2 => "5 GT/s",
            3 => "8 GT/s",
            4 => "16 GT/s",
            5 => "32 GT/s",
            _ => ""
        };
    }

    static string Short(string message) => message.Length <= 140 ? message : message[..140];
}

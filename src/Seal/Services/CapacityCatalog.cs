using Seal.Models;

namespace Seal.Services;

public static class CapacityCatalog
{
    sealed record Chip(string Key, string Title, string Generation, int Streams, int Mhz, int MaxMbps);

    static readonly Chip[] Chips =
    [
        new("be202", "Intel BE202", "Wi-Fi 7", 2, 320, 5800),
        new("be200", "Intel BE200", "Wi-Fi 7", 2, 320, 5800),
        new("ax411", "Intel AX411", "Wi-Fi 6E", 2, 160, 2402),
        new("ax211", "Intel AX211", "Wi-Fi 6E", 2, 160, 2402),
        new("ax210", "Intel AX210", "Wi-Fi 6E", 2, 160, 2402),
        new("ax203", "Intel AX203", "Wi-Fi 6", 2, 80, 1201),
        new("ax201", "Intel AX201", "Wi-Fi 6", 2, 160, 2402),
        new("ax200", "Intel AX200", "Wi-Fi 6", 2, 160, 2402),
        new("killer ax1675", "Killer AX1675", "Wi-Fi 6E", 2, 160, 2402),
        new("killer ax1650", "Killer AX1650", "Wi-Fi 6", 2, 160, 2402),
        new("9560", "Intel Wireless-AC 9560", "Wi-Fi 5", 2, 160, 1733),
        new("9462", "Intel Wireless-AC 9462", "Wi-Fi 5", 1, 80, 433),
        new("9260", "Intel Wireless-AC 9260", "Wi-Fi 5", 2, 160, 1733),
        new("8265", "Intel Wireless-AC 8265", "Wi-Fi 5", 2, 160, 867),
        new("8260", "Intel Wireless-AC 8260", "Wi-Fi 5", 2, 80, 867),
        new("7265", "Intel Wireless-AC 7265", "Wi-Fi 5", 2, 80, 867),
        new("7260", "Intel Wireless-AC 7260", "Wi-Fi 5", 2, 80, 867),
        new("mt7925", "MediaTek MT7925", "Wi-Fi 7", 2, 160, 2882),
        new("mt7922", "MediaTek MT7922", "Wi-Fi 6E", 2, 160, 2402),
        new("mt7921", "MediaTek MT7921", "Wi-Fi 6", 2, 80, 1201),
        new("rtl8852", "Realtek RTL8852", "Wi-Fi 6", 2, 80, 1201),
        new("rtl8822", "Realtek RTL8822", "Wi-Fi 5", 2, 80, 867),
        new("rtl8821", "Realtek RTL8821", "Wi-Fi 5", 1, 80, 433),
        new("qcnfa765", "Qualcomm FastConnect 6900", "Wi-Fi 6E", 2, 160, 2402)
    ];

    public static HardwareCapacity Describe(string description, string kind, string radioTypes)
    {
        if (kind == "Virtual")
        {
            return new HardwareCapacity
            {
                Summary = "Virtual adapter",
                Detail = "Windows created this adapter in software. It does not have a cable or a radio of its own."
            };
        }

        if (kind == "Bluetooth")
        {
            return new HardwareCapacity
            {
                MaxMbps = 3,
                Summary = "Bluetooth networking, about 3 Mbps",
                Detail = "This entry is the Bluetooth personal-area adapter. Wi-Fi and Ethernet are separate devices."
            };
        }

        var blob = description.ToLowerInvariant();
        if (kind == "Wi-Fi")
            return DescribeWifi(blob, radioTypes);

        return DescribeEthernet(blob, description);
    }

    public static string? EstimateWidth(int? streams, double? mbps)
    {
        if (streams is not int spatialStreams || spatialStreams <= 0 || mbps is not double rate || rate <= 0)
            return null;

        var perStream = rate / spatialStreams;
        if (perStream > 700)
            return "about 160 MHz wide";
        if (perStream > 280)
            return "about 80 MHz wide";
        if (perStream > 120)
            return "about 40 MHz wide";
        if (perStream > 40)
            return "about 20 MHz wide";
        return null;
    }

    static HardwareCapacity DescribeWifi(string blob, string radioTypes)
    {
        foreach (var chip in Chips)
        {
            if (!blob.Contains(chip.Key, StringComparison.Ordinal))
                continue;

            return new HardwareCapacity
            {
                MaxMbps = chip.MaxMbps,
                Streams = chip.Streams,
                MaxChannelMhz = chip.Mhz,
                Summary = $"Up to {Format.Mbps(chip.MaxMbps)} · {chip.Streams} streams · {chip.Mhz} MHz",
                Detail = $"{chip.Title} is a {chip.Generation} adapter. {Format.Mbps(chip.MaxMbps)} is the fastest link it can negotiate with a router that offers {chip.Mhz} MHz and {chip.Streams} streams. The internet plan is a separate limit."
            };
        }

        var newest = NewestRadio(radioTypes);
        var generation = string.IsNullOrEmpty(newest) ? "Wi-Fi" : WifiReport.Generation(newest);
        var radios = string.IsNullOrWhiteSpace(radioTypes) ? "The driver did not list radio types." : "The driver reports " + radioTypes.Replace(" ", ", ") + ".";
        return new HardwareCapacity
        {
            Summary = generation + " adapter",
            Detail = radios + " Seal does not have a rated maximum for this exact chip, so the live link speed is the number to trust."
        };
    }

    static HardwareCapacity DescribeEthernet(string blob, string description)
    {
        var known = new (string[] Keys, int Mbps, string Title)[]
        {
            (["10 gigabit", "10gbe", "x550", "x540", "x710", "aqc107", "aqc113"], 10000, "10 Gigabit Ethernet"),
            (["5 gigabit", "5gbe", "aqc111", "aqc114"], 5000, "5 Gigabit Ethernet"),
            (["2.5 gigabit", "2.5gbe", "i225", "i226", "e2600", "e3100", "rtl8125"], 2500, "2.5 Gigabit Ethernet"),
            (["gigabit", "e2500", "e2200", "e2400", "i219", "i218", "i217", "i211", "i210", "rtl8111", "rtl8168"], 1000, "Gigabit Ethernet"),
            (["fast ethernet"], 100, "Fast Ethernet")
        };

        foreach (var entry in known)
        {
            if (!entry.Keys.Any(key => blob.Contains(key, StringComparison.Ordinal)))
                continue;

            var name = ShortName(description);
            return new HardwareCapacity
            {
                MaxMbps = entry.Mbps,
                Summary = $"Up to {Format.Mbps(entry.Mbps)}",
                Detail = $"{name} is a {entry.Title.ToLowerInvariant()} controller. {Format.Mbps(entry.Mbps)} is what the port can carry when the cable and the other end agree."
            };
        }

        return new HardwareCapacity
        {
            Summary = "Ethernet",
            Detail = "The rated maximum was not recognized from the adapter name. When a cable is connected, the negotiated speed is the rate the link is actually running at."
        };
    }

    static string ShortName(string description)
    {
        var trimmed = description.Replace("Controller", "", StringComparison.OrdinalIgnoreCase).Trim();
        return string.IsNullOrEmpty(trimmed) ? "This adapter" : trimmed;
    }

    static string NewestRadio(string radioTypes)
    {
        foreach (var radio in new[] { "802.11be", "802.11ax", "802.11ac", "802.11n", "802.11a", "802.11g", "802.11b" })
        {
            if (radioTypes.Contains(radio, StringComparison.OrdinalIgnoreCase))
                return radio;
        }

        return "";
    }
}

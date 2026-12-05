using System.Globalization;
using Microsoft.Win32;

namespace Seal.Services;

public static class Format
{
    public static string Mbps(double mbps)
    {
        if (mbps <= 0 || double.IsNaN(mbps) || double.IsInfinity(mbps))
            return "—";
        if (mbps >= 1000)
            return $"{mbps / 1000:0.00} Gbps";
        if (mbps >= 100)
            return $"{mbps:0} Mbps";
        if (mbps >= 10)
            return $"{mbps:0.0} Mbps";
        if (mbps >= 1)
            return $"{mbps:0.00} Mbps";
        return $"{mbps * 1000:0} Kbps";
    }

    public static string FromBytesPerSecond(long bytesPerSecond) =>
        Mbps(bytesPerSecond * 8.0 / 1_000_000.0);

    public static string Megabytes(long bytes)
    {
        if (bytes < 1_000_000)
            return $"{bytes / 1000.0:0} KB";
        return $"{bytes / 1_000_000.0:0.0} MB";
    }

    public static string Mac(byte[] bytes) =>
        bytes.Length == 0 ? "" : string.Join(":", bytes.Select(part => part.ToString("X2")));
}

public static class OsInfo
{
    public static string Label()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var product = key?.GetValue("ProductName") as string ?? "Windows";
            var display = key?.GetValue("DisplayVersion") as string ?? "";
            var buildText = key?.GetValue("CurrentBuild") as string ?? "";
            if (int.TryParse(buildText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var build) &&
                build >= 22000 &&
                product.StartsWith("Windows 10", StringComparison.Ordinal))
            {
                product = product.Replace("Windows 10", "Windows 11");
            }

            return string.IsNullOrEmpty(display) ? product : $"{product} {display}";
        }
        catch
        {
            return Environment.OSVersion.VersionString;
        }
    }
}

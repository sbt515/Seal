namespace Seal.Services;

public static class OuiLookup
{
    static readonly Dictionary<string, string> Map = Load();

    public static void Warm()
    {
        _ = Map.Count;
    }

    public static string Vendor(string mac)
    {
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length < 6)
            return "—";
        return Map.TryGetValue(hex[..6], out var name) ? name : "—";
    }

    static Dictionary<string, string> Load()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var assembly = typeof(OuiLookup).Assembly;
        var resource = assembly.GetManifestResourceNames().FirstOrDefault(name => name.EndsWith("oui.txt", StringComparison.OrdinalIgnoreCase));
        if (resource == null)
            return map;

        using var stream = assembly.GetManifestResourceStream(resource);
        if (stream == null)
            return map;

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length < 8 || line[6] != ' ')
                continue;
            var key = line[..6];
            var value = line[7..].Trim();
            if (key.All(Uri.IsHexDigit) && value.Length > 0)
                map[key] = value;
        }

        return map;
    }
}

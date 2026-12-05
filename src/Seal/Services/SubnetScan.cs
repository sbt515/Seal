using System.Net.NetworkInformation;

namespace Seal.Services;

public static class SubnetScan
{
    public static async Task SweepAsync(string ip, int prefix, IProgress<string>? progress, CancellationToken ct)
    {
        var hosts = Hosts(ip, prefix).ToList();
        progress?.Report($"Scanning {hosts.Count} local addresses…");
        using var gate = new SemaphoreSlim(48);
        var tasks = hosts.Select(async host =>
        {
            await gate.WaitAsync(ct);
            try
            {
                using var ping = new Ping();
                await ping.SendPingAsync(host, 280);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // No reply still creates an ARP lookup, which is what the device list needs.
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks);
    }

    public static int ClampPrefix(int prefix) => prefix < 24 ? 24 : prefix > 30 ? 30 : prefix;

    static IEnumerable<string> Hosts(string ip, int prefix)
    {
        prefix = ClampPrefix(prefix <= 0 ? 24 : prefix);
        var bytes = IPAddress.Parse(ip).GetAddressBytes();
        var address = (uint)((bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3]);
        var hostBits = 32 - prefix;
        var mask = uint.MaxValue << hostBits;
        var network = address & mask;
        var count = 1u << hostBits;
        for (var index = 1u; index < count - 1; index++)
        {
            var host = network + index;
            if (host == address)
                continue;
            yield return $"{(host >> 24) & 255}.{(host >> 16) & 255}.{(host >> 8) & 255}.{host & 255}";
        }
    }
}

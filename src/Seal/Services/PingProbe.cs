using System.Net.NetworkInformation;
using Seal.Models;

namespace Seal.Services;

public static class PingProbe
{
    public static async Task<(PingReport? Router, PingReport? Internet)> MeasureAsync(string? gateway, CancellationToken ct)
    {
        var routerTask = string.IsNullOrWhiteSpace(gateway)
            ? Task.FromResult<PingReport?>(null)
            : ProbeRouter();

        async Task<PingReport?> ProbeRouter() => await ProbeAsync(gateway!, "Router", ct);
        var cloudflare = ProbeAsync("1.1.1.1", "Internet", ct);
        var google = ProbeAsync("8.8.8.8", "Internet", ct);
        await Task.WhenAll(routerTask, (Task)cloudflare, google);
        var first = await cloudflare;
        var second = await google;
        var internet = first is { Received: > 0 } ? first : second is { Received: > 0 } ? second : first;
        return (await routerTask, internet);
    }

    public static async Task<PingReport> ProbeAsync(string target, string role, CancellationToken ct)
    {
        const int attempts = 5;
        var samples = new List<double>(attempts);
        using var ping = new Ping();
        for (var index = 0; index < attempts; index++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(target, 1000);
                if (reply.Status == IPStatus.Success)
                    samples.Add(reply.RoundtripTime);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // A failed attempt counts as loss.
            }

            if (index < attempts - 1)
                await Task.Delay(70, ct);
        }

        double? jitter = null;
        if (samples.Count >= 2)
        {
            double total = 0;
            for (var index = 1; index < samples.Count; index++)
                total += Math.Abs(samples[index] - samples[index - 1]);
            jitter = total / (samples.Count - 1);
        }

        return new PingReport
        {
            Target = target,
            Role = role,
            Sent = attempts,
            Received = samples.Count,
            MinMs = samples.Count == 0 ? null : samples.Min(),
            AverageMs = samples.Count == 0 ? null : samples.Average(),
            MaxMs = samples.Count == 0 ? null : samples.Max(),
            JitterMs = jitter,
            Error = samples.Count == 0 ? "No reply" : null
        };
    }
}

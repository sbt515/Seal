using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using Seal.Models;

namespace Seal.Services;

public sealed record SpeedOptions(int DownSeconds, long DownCapBytes, int UpSeconds, long UpCapBytes, int ParallelDown, int ParallelUp)
{
    public static SpeedOptions Standard { get; } = new(7, 200_000_000, 5, 40_000_000, 4, 2);
    public static SpeedOptions Quick { get; } = new(3, 20_000_000, 2, 8_000_000, 3, 1);
}

public static class SpeedTest
{
    const string DownUrl = "https://speed.cloudflare.com/__down";
    const string UpUrl = "https://speed.cloudflare.com/__up";

    public static async Task<SpeedTestReport> RunAsync(SpeedOptions options, IProgress<SpeedProgress>? progress, CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            MaxConnectionsPerServer = 8,
            ConnectTimeout = TimeSpan.FromSeconds(8)
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Seal/1.0 (Windows network health check)");

        var latency = new List<double>();
        var server = "Cloudflare";
        for (var index = 0; index < 4; index++)
        {
            ct.ThrowIfCancellationRequested();
            var watch = Stopwatch.StartNew();
            try
            {
                using var response = await http.GetAsync(DownUrl + "?bytes=0", HttpCompletionOption.ResponseHeadersRead, ct);
                watch.Stop();
                if (!response.IsSuccessStatusCode)
                    continue;
                server = ServerName(response) ?? server;
                if (index > 0)
                    latency.Add(watch.Elapsed.TotalMilliseconds);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // The timed transfer below reports a real failure if nothing can be reached.
            }
        }

        var down = await TransferDownload(http, options, progress, value => server = value ?? server, ct);
        string? uploadNote = null;
        TransferResult up;
        try
        {
            up = await TransferUpload(http, options, progress, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            up = new TransferResult(0, 0);
            uploadNote = "Upload did not complete. " + Short(ex.Message);
        }

        if (down.Bytes < 50_000)
            throw new InvalidOperationException("Cloudflare sent almost no data. The link speed and ping above are still valid.");

        return new SpeedTestReport
        {
            DownloadMbps = Rate(down),
            UploadMbps = up.Bytes < 50_000 ? null : Rate(up),
            HttpLatencyMs = latency.Count == 0 ? null : Median(latency),
            Server = server,
            UploadNote = uploadNote,
            DownBytes = down.Bytes,
            UpBytes = up.Bytes,
            DownSeconds = down.Seconds,
            UpSeconds = up.Seconds,
            CompletedAt = DateTime.Now
        };
    }

    static async Task<TransferResult> TransferDownload(HttpClient http, SpeedOptions options, IProgress<SpeedProgress>? progress, Action<string?> server, CancellationToken ct)
    {
        long total = 0;
        var clock = Stopwatch.StartNew();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(options.DownSeconds + 5));
        using var reports = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reporter = Report(progress, "Downloading", clock, () => Interlocked.Read(ref total), options.DownSeconds, reports.Token);
        var workers = Enumerable.Range(0, options.ParallelDown).Select(_ => Task.Run(async () =>
        {
            var buffer = new byte[65536];
            while (clock.Elapsed.TotalSeconds < options.DownSeconds && Interlocked.Read(ref total) < options.DownCapBytes && !budget.IsCancellationRequested)
            {
                try
                {
                    using var response = await http.GetAsync(DownUrl + "?bytes=8000000", HttpCompletionOption.ResponseHeadersRead, budget.Token);
                    response.EnsureSuccessStatusCode();
                    server(ServerName(response));
                    await using var stream = await response.Content.ReadAsStreamAsync(budget.Token);
                    while (true)
                    {
                        var read = await stream.ReadAsync(buffer, budget.Token);
                        if (read <= 0)
                            break;
                        Interlocked.Add(ref total, read);
                        if (clock.Elapsed.TotalSeconds >= options.DownSeconds || Volatile.Read(ref total) >= options.DownCapBytes)
                            return;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return;
                }
            }
        }, budget.Token)).ToArray();

        try
        {
            await Task.WhenAll(workers);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The time box closed the connections.
        }
        finally
        {
            reports.Cancel();
        }

        clock.Stop();
        await reporter;
        return new TransferResult(Interlocked.Read(ref total), Math.Max(clock.Elapsed.TotalSeconds, 0.001));
    }

    static async Task<TransferResult> TransferUpload(HttpClient http, SpeedOptions options, IProgress<SpeedProgress>? progress, CancellationToken ct)
    {
        long total = 0;
        var clock = Stopwatch.StartNew();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(options.UpSeconds + 5));
        var chunk = Math.Min(4_000_000, options.UpCapBytes);
        using var reports = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reporter = Report(progress, "Uploading", clock, () => Interlocked.Read(ref total), options.UpSeconds, reports.Token);
        var workers = Enumerable.Range(0, options.ParallelUp).Select(_ => Task.Run(async () =>
        {
            while (clock.Elapsed.TotalSeconds < options.UpSeconds && Interlocked.Read(ref total) < options.UpCapBytes && !budget.IsCancellationRequested)
            {
                try
                {
                    using var content = new StreamContent(new PatternStream(chunk), 65536);
                    content.Headers.ContentLength = chunk;
                    content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    using var response = await http.PostAsync(UpUrl, content, budget.Token);
                    response.EnsureSuccessStatusCode();
                    Interlocked.Add(ref total, chunk);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return;
                }
            }
        }, budget.Token)).ToArray();

        try
        {
            await Task.WhenAll(workers);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }
        finally
        {
            reports.Cancel();
        }

        clock.Stop();
        await reporter;
        return new TransferResult(Interlocked.Read(ref total), Math.Max(clock.Elapsed.TotalSeconds, 0.001));
    }

    static async Task Report(IProgress<SpeedProgress>? progress, string phase, Stopwatch clock, Func<long> bytes, int seconds, CancellationToken ct)
    {
        try
        {
            while (clock.IsRunning && clock.Elapsed.TotalSeconds < seconds + 0.5 && !ct.IsCancellationRequested)
            {
                var elapsed = Math.Max(clock.Elapsed.TotalSeconds, 0.05);
                var seen = bytes();
                progress?.Report(new SpeedProgress(phase, seen * 8.0 / elapsed / 1_000_000.0, seen));
                await Task.Delay(200, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // The test finished or the user stopped it.
        }
    }

    static double Rate(TransferResult result) => result.Bytes * 8.0 / result.Seconds / 1_000_000.0;

    static double Median(List<double> values)
    {
        var sorted = values.OrderBy(value => value).ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    static string? ServerName(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("CF-RAY", out var values))
            return null;
        var ray = values.FirstOrDefault();
        if (string.IsNullOrEmpty(ray))
            return null;
        var dash = ray.LastIndexOf('-');
        return dash < 0 || dash == ray.Length - 1 ? "Cloudflare" : "Cloudflare " + ray[(dash + 1)..];
    }

    static string Short(string message) => message.Length <= 160 ? message : message[..160];

    readonly record struct TransferResult(long Bytes, double Seconds);

    sealed class PatternStream : Stream
    {
        readonly long _length;
        long _position;

        public PatternStream(long length) => _length = length;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => ReadInto(buffer.AsSpan(offset, count));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(ReadInto(buffer.Span));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        int ReadInto(Span<byte> buffer)
        {
            var remaining = _length - _position;
            if (remaining <= 0)
                return 0;
            var count = (int)Math.Min(buffer.Length, remaining);
            buffer[..count].Fill(0x5A);
            _position += count;
            return count;
        }
    }
}

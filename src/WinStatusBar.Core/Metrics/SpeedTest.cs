using System.Diagnostics;
using System.Net;

namespace WinStatusBar.Core.Metrics;

public enum SpeedTestPhase { Latency, Download, Upload, Done }

public enum SpeedTestStatus { Unavailable, Partial, Complete }

public sealed record SpeedTestResult(double? DownloadMbps, double? UploadMbps, double? LatencyMs, bool TimedOut = false)
{
    public SpeedTestStatus Status => (DownloadMbps, UploadMbps, LatencyMs) switch
    {
        (null, null, null) => SpeedTestStatus.Unavailable,
        (> 0, > 0, >= 0) => SpeedTestStatus.Complete,
        _ => SpeedTestStatus.Partial,
    };
}

/// <summary>
/// Teste de velocidade contra os servidores públicos de teste da Cloudflare (speed.cloudflare.com). Só dados
/// aleatórios de teste trafegam; nada do PC é enviado. Completo (botão Testar): 4 conexões por ~8 s por direção,
/// descartando o 1º segundo do download. Leve (<see cref="Light"/>, teste automático): até 3 s por direção, no máximo 12 MB de
/// download e 4 MB de upload, por isso fica abaixo do real em conexões muito rápidas.
/// </summary>
public sealed class SpeedTest
{
    private const string Down = "https://speed.cloudflare.com/__down?bytes=", Up = "https://speed.cloudflare.com/__up";
    private static readonly HttpClient Shared = CreateClient();
    private readonly HttpClient Http = Shared;
    private readonly TimeSpan Duration = TimeSpan.FromSeconds(8), Warmup = TimeSpan.FromSeconds(1);
    private readonly int Poll = 200;
    private readonly long DownCap, UpCap, DownChunk = 50_000_000, UpChunk = 1_000_000;
    internal TimeSpan LatencyLimit { get; init; } = TimeSpan.FromSeconds(6);
    internal TimeSpan TotalLimit { get; init; } = TimeSpan.FromSeconds(25);

    public SpeedTest() { }

    internal SpeedTest(TimeSpan duration, TimeSpan warmup, long downCap, long upCap, HttpClient client)
    {
        Http = client;
        Duration = duration; Warmup = warmup; Poll = 50;
        DownCap = downCap; UpCap = upCap; DownChunk = downCap / 4; UpChunk = upCap / 4;
    }

    public static SpeedTest Light() => Light(Shared);
    internal static SpeedTest Light(HttpClient client) => new(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(0.5), 12_000_000, 4_000_000, client);

    /// <summary>Fase e valor parcial (Mbps ou ms), chamado várias vezes por segundo fora da thread de UI.</summary>
    public event Action<SpeedTestPhase, double>? Progress;

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None, PooledConnectionLifetime = TimeSpan.FromMinutes(1) };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WinStatusBar-SpeedTest/1.0");
        return client;
    }

    public async Task<SpeedTestResult> RunAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TotalLimit);
        using var ping = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        ping.CancelAfter(LatencyLimit);
        double? latency = await LatencyAsync(ping.Token);
        bool timedOut = latency is null && ping.IsCancellationRequested;
        var down = await MeasureAsync(SpeedTestPhase.Download, DownloadWorker, DownCap, budget.Token);
        var up = await MeasureAsync(SpeedTestPhase.Upload, UploadWorker, UpCap, budget.Token);
        ct.ThrowIfCancellationRequested();
        Progress?.Invoke(SpeedTestPhase.Done, 0);
        return new SpeedTestResult(down.Rate, up.Rate, latency,
            timedOut || down.TimedOut || up.TimedOut || budget.IsCancellationRequested);
    }

    private async Task<double?> LatencyAsync(CancellationToken ct)
    {
        var samples = new List<double>();
        for (int i = 0; i < 6 && !ct.IsCancellationRequested; i++)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                if (!await Task.Run(() => PingAsync(ct), ct).WaitAsync(ct)) continue;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch { continue; }
            if (i > 0) samples.Add(sw.Elapsed.TotalMilliseconds); // a 1ª inclui DNS/TLS
            if (samples.Count > 0) Progress?.Invoke(SpeedTestPhase.Latency, samples.Min());
        }
        return samples.Count == 0 ? null : samples.Order().ElementAt(samples.Count / 2);
    }

    private async Task<bool> PingAsync(CancellationToken ct)
    {
        using var response = await Http.GetAsync(Down + "0", HttpCompletionOption.ResponseHeadersRead, ct);
        return response.IsSuccessStatusCode;
    }

    private delegate Task Worker(Counter counter, CancellationToken ct);
    private sealed class Counter
    {
        public long Bytes;
        private long _reserved;

        // Cada conexão reserva seu bloco antes de iniciar o HTTP, inclusive durante o aquecimento.
        public bool Reserve(long length, long limit)
            => limit == 0 || Interlocked.Add(ref _reserved, length) <= limit;
    }

    private async Task<(double? Rate, bool TimedOut)> MeasureAsync(SpeedTestPhase phase, Worker worker, long cap, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return (null, true);
        var counter = new Counter();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sw = Stopwatch.StartNew();
        stop.CancelAfter(Duration);
        var token = stop.Token;
        var workers = Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => worker(counter, token))));
        long warmBytes = 0;
        double warmTime = 0;
        try
        {
            while (!workers.IsCompleted && !token.IsCancellationRequested)
            {
                await Task.WhenAny(workers, Task.Delay(Poll, token));
                long bytes = Interlocked.Read(ref counter.Bytes);
                double now = sw.Elapsed.TotalSeconds;
                // O upload é confirmado por resposta. Nunca atribuir ao período pós-aquecimento
                // blocos começados antes dele. Em testes limitados usar a janela inteira.
                if (phase == SpeedTestPhase.Download && cap == 0 && warmTime == 0 && now >= Warmup.TotalSeconds)
                    (warmBytes, warmTime) = (bytes, now);
                if (bytes > warmBytes && now > warmTime)
                    Progress?.Invoke(phase, (bytes - warmBytes) * 8 / (now - warmTime) / 1e6);
            }
            long total = Interlocked.Read(ref counter.Bytes);
            double elapsed = sw.Elapsed.TotalSeconds;
            if (total == 0 || elapsed <= 0) return (null, token.IsCancellationRequested);
            double rate = total > warmBytes && elapsed > warmTime
                ? (total - warmBytes) * 8 / (elapsed - warmTime) / 1e6
                : total * 8 / elapsed / 1e6;
            return (rate, false);
        }
        finally { stop.Cancel(); }
    }

    private async Task DownloadWorker(Counter counter, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        while (!ct.IsCancellationRequested && counter.Reserve(DownChunk, DownCap))
        {
            try
            {
                using var r = await Http.GetAsync(Down + DownChunk, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!r.IsSuccessStatusCode) return;
                await using var s = await r.Content.ReadAsStreamAsync(ct);
                long remaining = DownChunk;
                while (remaining > 0)
                {
                    int n = await s.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), ct);
                    if (n == 0 || ct.IsCancellationRequested) return;
                    remaining -= n;
                    Interlocked.Add(ref counter.Bytes, n);
                }
            }
            catch { return; }
        }
    }

    private async Task UploadWorker(Counter counter, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && counter.Reserve(UpChunk, UpCap))
        {
            try
            {
                using var content = new RandomContent(UpChunk);
                using var r = await Http.PostAsync(Up, content, ct);
                if (!r.IsSuccessStatusCode || !content.Sent || ct.IsCancellationRequested) return;
                Interlocked.Add(ref counter.Bytes, UpChunk);
            }
            catch { return; }
        }
    }

    /// <summary>Serializar o corpo não confirma que o serviço aceitou a transferência.</summary>
    private sealed class RandomContent(long length) : HttpContent
    {
        public bool Sent { get; private set; }
        private static readonly byte[] Block = CreateBlock();
        private static byte[] CreateBlock() { var b = new byte[64 * 1024]; Random.Shared.NextBytes(b); return b; }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            long left = length;
            while (left > 0)
            {
                int n = (int)Math.Min(Block.Length, left);
                await stream.WriteAsync(Block.AsMemory(0, n), ct);
                left -= n;
            }
            Sent = true;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override bool TryComputeLength(out long l) { l = length; return true; }
    }
}

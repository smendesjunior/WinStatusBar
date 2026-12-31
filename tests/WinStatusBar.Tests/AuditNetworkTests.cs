using System.Net;
using System.Text.Json;
using WinStatusBar.Core.Ipc;
using WinStatusBar.Core.Metrics;
using Xunit;

namespace WinStatusBar.Tests;

public class AuditNetworkTests
{
    [Fact]
    public void IdleReaderDoesNotRetainAnHourOfTraffic()
    {
        var window = new TrafficWindow();
        for (int i = 0; i < 360000; i++) window.Record(i * 10, 17, 100, true);
        var now = DateTimeOffset.UtcNow;
        var row = Assert.Single(window.Read(3599999, now).Top);
        Assert.Equal(10000, row.RecvPerSec);
        Assert.Equal(0, row.SendPerSec);
        Assert.Empty(window.Read(3603100, now).Top);
        for (uint id = 1; id <= 10000; id++) window.Record(3603200, id, 100, true);
        var full = window.Read(3603200, now);
        Assert.Equal(NetUsageState.Partial, full.State);
        Assert.InRange(full.Top.Count, 1, 4096);
        Assert.Equal(NetUsageState.Measured, window.Read(3606300, now).State);
    }

    [Fact]
    public void AllProcessesContributeBeforeRankingAndHomonymsStaySeparate()
    {
        var window = new TrafficWindow();
        for (uint pid = 1; pid <= 32; pid++) window.Record(1000, pid, pid <= 20 ? 303 : 300, true);
        var reading = window.Read(1100, DateTimeOffset.UtcNow);
        var apps = reading.Rank(e => e.Pid > 20 ? @"D:\Suite\App.exe" : $@"C:\{e.Pid}\App.exe");
        Assert.Equal(5, apps.Count);
        Assert.Equal(1200, apps[0].Recv);
        Assert.Equal(12, apps[0].Count);
        Assert.Equal(101, apps[1].Recv);
    }

    [Fact]
    public void UnknownCollectorIsNotAnIdleCollector()
    {
        var legacy = JsonSerializer.Deserialize("""{"Top":[],"ObservedAt":"2026-12-31T10:00:00Z"}""",
            NetUsageJson.Default.NetUsageReading)!;
        Assert.Equal(NetUsageState.Unconfirmed, legacy.State);
        var now = DateTimeOffset.UtcNow;
        var measured = new TrafficWindow().Read(5000, now);
        Assert.True(measured.IsCurrent(now));
        Assert.False(measured.IsCurrent(now.AddMinutes(1)));
        Assert.False(measured.IsCurrent(now.AddMinutes(-1)));
        Assert.Equal(NetUsageState.Measured, measured.State);
        Assert.Empty(measured.Top);
        var stopped = measured with { State = NetUsageState.Stopped };
        var payload = JsonSerializer.Serialize(stopped, NetUsageJson.Default.NetUsageReading);
        Assert.Equal(NetUsageState.Stopped, JsonSerializer.Deserialize(payload, NetUsageJson.Default.NetUsageReading)!.State);
    }

    [Fact]
    public void AdapterChangeAndCounterResetRequireANewBaseline()
    {
        using var p = new NetworkMetricsProvider();
        static NetworkMetricsProvider.Row Row(ulong id, ulong value) => new(new(id, "n", "", 6, true, true), value, 0, true, false);
        p.Sample([Row(1, 100)], 100);
        Assert.Null(p.Sample([Row(2, 400)], 101).DownloadBytesPerSec);
        Assert.Equal(0d, p.Sample([Row(2, 400)], 102).DownloadBytesPerSec);
        Assert.Equal(30d, p.Sample([Row(2, 430)], 103).DownloadBytesPerSec);
        Assert.Null(p.Sample([Row(2, 5)], 104).DownloadBytesPerSec);
        Assert.Null(p.Sample([], 105).UploadBytesPerSec);
    }

    private sealed class Meter : HttpMessageHandler
    {
        public long Downloads, Uploads;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Yield();
            if (request.Content is { } content)
            {
                Interlocked.Add(ref Uploads, content.Headers.ContentLength!.Value);
                await content.CopyToAsync(Stream.Null, ct);
            }
            int size = request.Method == HttpMethod.Get ? int.Parse(request.RequestUri!.Query.Split('=')[1]) : 0;
            Interlocked.Add(ref Downloads, size);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[size]) };
        }
    }

    [Fact]
    public async Task LightProbeReservesItsBudgetBeforeSending()
    {
        var meter = new Meter();
        using var client = new HttpClient(meter);
        var result = await SpeedTest.Light(client).RunAsync(default);
        Assert.Equal(12_000_000, meter.Downloads);
        Assert.Equal(4_000_000, meter.Uploads);
        Assert.True(result.DownloadMbps > 0 && result.UploadMbps > 0);
    }
}

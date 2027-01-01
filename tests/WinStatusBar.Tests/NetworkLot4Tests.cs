using System.Net;
using WinStatusBar.Core.Ipc;
using WinStatusBar.Core.Metrics;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class NetworkLot4Tests
{
    private static NetworkMetricsProvider.Row Link(ulong id, string alias, ulong bytes, bool up = true)
        => new(new(id, alias, "private description", id == 1 ? 71u : 6u, true, up), bytes, 0, true, false);

    [Fact]
    public void PhysicalScopeSurvivesRenamingButNotAReplacementOrManualSwitch()
    {
        using var meter = new NetworkMetricsProvider(prime: false);
        var history = new NetworkHistory();
        NetworkSample Read(int tick, params NetworkMetricsProvider.Row[] links)
        {
            var reading = meter.Sample(links, tick);
            history.Add(reading, tick * 1000L);
            return reading;
        }
        Read(1, Link(1, "A", 0), Link(2, "B", 0));
        var all = Read(2, Link(2, "B", 50), Link(1, "C", 100));
        Assert.Equal(150, all.DownloadBytesPerSec);
        Assert.Equal("C", all.Highlight?.Alias);
        Assert.False(all.Manual);
        Assert.Equal(2, history.Snapshot().Download.Values.Length);
        meter.ManualInterface = "B";
        Assert.True(Read(3, Link(1, "C", 110), Link(2, "B", 100)).Manual);
        Assert.True(double.IsNaN(Assert.Single(history.Snapshot().Download.Values)));
        Read(4, Link(2, "B", 100));
        Assert.Equal(0, history.Snapshot().Download.Values[^1]);
        var fallback = Read(5, Link(1, "C", 120), Link(2, "B", 100, false));
        Assert.True(fallback.Fallback);
        Assert.Equal("C", fallback.Highlight?.Alias);
        Assert.True(double.IsNaN(Assert.Single(history.Snapshot().Download.Values)));
        Read(6, Link(1, "C", 150));
        meter.ResetBaseline();
        Assert.Null(Read(7, Link(1, "C", 250)).DownloadBytesPerSec);
        Assert.True(double.IsNaN(history.Snapshot().Download.Values[^1]));
        Read(8, Link(3, "C", 1520));
        Assert.True(double.IsNaN(Assert.Single(history.Snapshot().Download.Values)));
    }

    [Fact]
    public void MissingIntervalsNeverFabricateAZeroOrAWeightedAverage()
    {
        var history = new RateHistory();
        history.Add(6, 0);
        history.Add(null, 500);
        history.Add(10, 1000);
        history.Add(8, 2000);
        Assert.True(double.IsNaN(history.Snapshot()[1]));
        Assert.Equal(7, history.Snapshot().Where(double.IsFinite).Average());
        history.Add(null, 12000);
        Assert.All(history.Snapshot().TakeLast(10), value => Assert.True(double.IsNaN(value)));
    }

    [Fact]
    public async Task ManualReservationPreemptsAutomaticAndWaitsForItsOwner()
    {
        var coordinator = new SpeedTestCoordinator();
        using var automatic = coordinator.Reserve(manual: false)!;
        using var manual = coordinator.Reserve(manual: true)!;
        Assert.True(automatic.Token.IsCancellationRequested);
        Assert.False(manual.Ready.IsCompleted);
        Assert.Null(coordinator.Reserve(manual: true));
        Assert.Null(coordinator.Reserve(manual: false));
        automatic.Dispose();
        await manual.Ready.WaitAsync(TimeSpan.FromSeconds(1));
        automatic.Dispose();
        Assert.Null(coordinator.Reserve(manual: false));
        manual.Dispose();
        using var next = coordinator.Reserve(manual: false);
        Assert.NotNull(next);
        coordinator.CancelAll();
        Assert.True(next.Token.IsCancellationRequested);
    }

    [Fact]
    public void AllPhaseCombinationsClassifyWithoutFavoringDownload()
    {
        for (int mask = 0; mask < 8; mask++)
        {
            var result = new SpeedTestResult((mask & 1) != 0 ? 1 : null,
                (mask & 2) != 0 ? 1 : null, (mask & 4) != 0 ? 0 : null);
            Assert.Equal(mask switch
            {
                0 => SpeedTestStatus.Unavailable, 7 => SpeedTestStatus.Complete,
                _ => SpeedTestStatus.Partial,
            }, result.Status);
        }
    }

    private sealed class Transport : HttpMessageHandler
    {
        public bool Reject, NoBody, Fail, NoDownload;
        public Task? UploadDelay, LatencyDelay;
        public int Uploads;
        public readonly TaskCompletionSource Sent = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Content is { } content)
            {
                if (!NoBody) await content.CopyToAsync(Stream.Null, ct);
                if (Interlocked.Increment(ref Uploads) == 4) Sent.TrySetResult();
                if (UploadDelay is not null) await UploadDelay;
                if (Fail) throw new HttpRequestException();
                return new(Reject ? HttpStatusCode.BadRequest : HttpStatusCode.OK);
            }
            int size = int.Parse(request.RequestUri!.Query.Split('=')[1]);
            if (size == 0 && LatencyDelay is not null) await LatencyDelay;
            return new(size > 0 && NoDownload ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
                { Content = new ByteArrayContent(new byte[size]) };
        }
    }

    private static SpeedTest Probe(HttpClient client, int duration = 1000) =>
        new(TimeSpan.FromMilliseconds(duration), TimeSpan.Zero, 4000, 4000, client);

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task RejectedIncompleteOrFailedPostsDoNotCount(bool reject, bool noBody, bool fail)
    {
        var transport = new Transport { Reject = reject, NoBody = noBody, Fail = fail };
        using var client = new HttpClient(transport);
        var test = Probe(client);
        bool uploadShown = false;
        test.Progress += (phase, _) => uploadShown |= phase == SpeedTestPhase.Upload;
        var result = await test.RunAsync(default);
        Assert.Equal(4, transport.Uploads);
        Assert.False(uploadShown);
        Assert.Null(result.UploadMbps);
        Assert.Equal(SpeedTestStatus.Partial, result.Status);
    }

    [Fact]
    public async Task TransferIsVisibleOnlyAfterAcceptanceAndMaySucceedWithoutDownload()
    {
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport { NoDownload = true, UploadDelay = accepted.Task };
        using var client = new HttpClient(transport);
        var test = Probe(client);
        bool uploadShown = false;
        test.Progress += (phase, _) => uploadShown |= phase == SpeedTestPhase.Upload;
        var running = test.RunAsync(default);
        await transport.Sent.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(uploadShown);
        accepted.SetResult();
        var result = await running;
        Assert.Equal(SpeedTestStatus.Partial, result.Status);
        Assert.True(result.UploadMbps > 0);
        Assert.Null(result.DownloadMbps);
    }

    [Fact]
    public async Task LateConfirmationCannotResurrectExpiredTransfer()
    {
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport { UploadDelay = accepted.Task };
        using var client = new HttpClient(transport);
        var result = await Probe(client, 200).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(4));
        accepted.SetResult();
        Assert.Null(result.UploadMbps);
        Assert.True(result.TimedOut);
        Assert.Equal(SpeedTestStatus.Partial, result.Status);
    }

    [Fact]
    public async Task ExpiredLatencyLeavesConfirmedTransfersAvailable()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport { LatencyDelay = pending.Task };
        using var client = new HttpClient(transport);
        var test = new SpeedTest(TimeSpan.FromSeconds(1), TimeSpan.Zero, 4000, 4000, client)
            { LatencyLimit = TimeSpan.FromMilliseconds(100) };
        var result = await test.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(4));
        pending.SetResult();
        Assert.Null(result.LatencyMs);
        Assert.True(result.TimedOut);
        Assert.True(result.DownloadMbps > 0 && result.UploadMbps > 0);
        Assert.Equal(SpeedTestStatus.Partial, result.Status);
    }

    [Fact]
    public async Task GlobalTimeoutAndExternalCancellationReleaseAnUnresponsivePing()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport { LatencyDelay = pending.Task };
        using var client = new HttpClient(transport);
        var test = new SpeedTest(TimeSpan.FromSeconds(1), TimeSpan.Zero, 4000, 4000, client)
            { TotalLimit = TimeSpan.FromMilliseconds(150) };
        var result = await test.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(result.TimedOut);
        Assert.Equal(SpeedTestStatus.Unavailable, result.Status);
        using var cancel = new CancellationTokenSource();
        var another = Probe(client).RunAsync(cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => another.WaitAsync(TimeSpan.FromSeconds(3)));
        pending.SetResult();
        Assert.Equal(SpeedTestStatus.Complete, (await Probe(client).RunAsync(default)).Status);
    }

    [Fact]
    public void WifiAttemptsSurviveReopeningAndRejectLateStatusByAdapterAndAttempt()
    {
        var requests = new WifiOperations();
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        var previous = requests.Begin(a, "A")!;
        Assert.Same(previous, Assert.Single(requests.Pending()));
        requests.Update(previous, WifiStage.Verifying);
        Assert.Null(requests.Begin(a, "B"));
        var independent = requests.Begin(b, "B");
        requests.Update(previous, WifiStage.Unknown);
        Assert.Equal(WifiStage.Unknown, requests.RecentResult()?.Stage);
        var next = requests.Begin(a, "B");
        Assert.Null(requests.RecentResult());
        Assert.NotNull(next);
        requests.Update(previous, WifiStage.Connected);
        Assert.Same(next, requests.Current(a));
        Assert.Same(independent, requests.Current(b));
        requests.Update(next, WifiStage.Failed);
        Assert.Equal(WifiStage.Failed, requests.Current(a)?.Stage);
    }

    [Fact]
    public void ProcessReuseAndExpiryInvalidateCachedPaths()
    {
        var cache = new ProcessPathCache();
        var first = DateTimeOffset.UtcNow;
        var started = first.UtcDateTime.AddSeconds(-1);
        int calls = 0;
        string Read() { calls++; return "app"; }
        for (int cycle = 0; cycle < 50; cycle++)
            for (uint pid = 1; pid <= 200; pid++)
                Assert.Equal("app", cache.Resolve(new(pid, 1, 0, first), started, cycle * 2000L, Read));
        Assert.Equal(1400, calls);
        var entry = new NetUsageEntry(1, 1, 0, first);
        Assert.Null(cache.Resolve(entry, first.UtcDateTime.AddSeconds(1), 100000, Read));
        Assert.Equal("next", cache.Resolve(entry, started.AddMilliseconds(500), 100000, () => "next"));
        Assert.Null(cache.Resolve(entry with { FirstEvent = null }, started, 100100, Read));
    }

    [Fact]
    public void OldSearchCannotPublishItsFailureOrOverwriteTheNextResult()
    {
        var state = new WinStatusBar.Services.AppListState();
        int old = state.Generation;
        state.Invalidate();
        int waiting = state.Generation;
        Assert.False(state.CanRender(old));
        state.Invalidate();
        Assert.False(state.CanRender(waiting));
        Assert.True(state.CanRender(state.Generation));
        Assert.True(state.Begin(new object()));
        Assert.False(state.CanRender(state.Generation));
        state.Invalidate();
        Assert.True(state.CanRender(state.Generation));
    }

    [Fact]
    public void CpuCountsFailAndRecoverTogetherWhileTheChartContinues()
    {
        int tick = 0;
        using var history = new CpuCoreHistory(false, () => tick++ switch
        {
            0 => new(1, 2, 3), 1 => null, 2 => throw new InvalidOperationException(), _ => new(0, 0, 0),
        });
        history.SampleTotal(10, 1000);
        Assert.Equal(new CpuCoreHistory.SystemCounts(1, 2, 3), history.Counts);
        history.SampleTotal(11, 2000);
        Assert.Null(history.Counts);
        history.SampleTotal(12, 3000);
        Assert.Null(history.Counts);
        history.SampleTotal(13, 4000);
        Assert.Equal(new CpuCoreHistory.SystemCounts(0, 0, 0), history.Counts);
        Assert.Equal([10d, 11d, 12d, 13d], history.TotalSnapshot());
    }

    [Fact]
    public void GpuHintRequiresAContemporaryPeakOutsideTheDisplayedEngines()
    {
        var adapter = new GpuAdapterInfo("A", 1, 24, 1, 1, false);
        var engines = new Dictionary<string, double> { ["Copy"] = 5, ["3D"] = 0, ["Compute"] = 90 };
        var gpu = new GpuSample(adapter, null, null, 90, [adapter]) { Engines = engines, ObservedMs = 1000 };
        Assert.Equal("Compute", gpu.DominantOutside(["Copy", "3D"], 1001, 2000));
        Assert.Null(gpu.DominantOutside(["Copy", "3D"], 5000, 2000));
        Assert.Null((gpu with { UtilizationPercent = null }).DominantOutside([], 1001, 2000));
        engines["Copy"] = 90;
        Assert.Null(gpu.DominantOutside(["Copy"], 1001, 2000));
        engines.Clear();
        engines[""] = 90;
        Assert.Equal("", gpu.DominantOutside(["Copy"], 1001, 2000));
    }

    [Fact]
    public void ConnectionLogIsOptInAnonymousBoundedAndSeparatesPausesAndRestarts()
    {
        var path = Path.Combine(Path.GetTempPath(), $"links-{Guid.NewGuid():N}.json");
        var now = DateTimeOffset.UtcNow;
        using var meter = new NetworkMetricsProvider(prime: false);
        var online = meter.Sample([Link(1, "never-persist-alias", 10)], 1);
        var offline = meter.Sample([Link(1, "never-persist-alias", 10, false)], 2);
        try
        {
            var log = new ConnectionHistory(path, now);
            log.Observe(online, now, false);
            Assert.False(File.Exists(path));
            log.SetEnabled(true, now);
            log.Observe(online, now, false);
            log.Observe(online, now.AddSeconds(1), false);
            Assert.Equal(ConnectionMedia.Wifi, Assert.Single(log.Snapshot(now.AddSeconds(1)).Periods).Media);
            log.Observe(offline, now.AddSeconds(3), true);
            log = new ConnectionHistory(path, now.AddSeconds(4));
            log.Observe(online, now.AddSeconds(5), false);
            Assert.Equal([ConnectionMedia.Wifi, ConnectionMedia.Gap, ConnectionMedia.Disconnected, ConnectionMedia.Gap, ConnectionMedia.Wifi],
                log.Snapshot(now.AddSeconds(5)).Periods.Select(p => p.Media));
            for (int i = 6; i < 130; i++) log.Observe(i % 2 == 0 ? offline : online, now.AddSeconds(i), false);
            Assert.Equal(100, log.Snapshot(now.AddSeconds(130)).Periods.Length);
            string raw = File.ReadAllText(path);
            Assert.DoesNotContain("never-persist-alias", raw);
            Assert.DoesNotContain("private description", raw);
            Assert.Empty(log.Snapshot(now.AddHours(25)).Periods);
            log.Clear(now.AddHours(25));
            Assert.Empty(new ConnectionHistory(path, now.AddHours(25)).Snapshot(now.AddHours(25)).Periods);
        }
        finally { File.Delete(path); }
    }
}

using WinStatusBar.Core;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Codex.ApiResume;
using WinStatusBar.Core.Metrics;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class MonitoringHubAuditTests
{
    [Fact]
    public void PrivateActivityKeepsOnlyTechnicalInformationAndDoesNotChangeTheOriginal()
    {
        const string marker = "ProjetoPrivado";
        var session = new AgentSession
        {
            Kind = AgentKind.Api, Id = "api:123", ProviderId = "custom", AgentName = marker,
            Title = marker, ProjectDir = @"C:\ProjetoPrivado", Caption = marker,
            ObservationSource = marker, Model = marker, State = AgentState.Running
        };
        var display = ActivityPrivacy.Session(session, true);
        Assert.DoesNotContain(marker, display.ToString());
        Assert.Equal(session.State.ToPt(), display.Caption);
        Assert.Equal(marker, ActivityPrivacy.Session(session, false).Caption);
        session.Title = null; // também não vaza o título derivado da pasta
        Assert.DoesNotContain(marker, ActivityPrivacy.Session(session, true).Title);
        Assert.Contains(marker, ActivityPrivacy.Session(session, false).Title);
        var steps = new[] { new ActivityStep(marker, "completed"), new ActivityStep(marker, "in_progress") };
        var safe = ActivityPrivacy.Steps(steps, true);
        Assert.DoesNotContain(marker, string.Join(" ", safe.Select(s => s.Text)));
        Assert.Equal(ActivityProgress.From(steps), ActivityProgress.From(safe));
        Assert.Same(steps, ActivityPrivacy.Steps(steps, false));
    }

    [Theory]
    [InlineData(ApiResumeState.WaitingForApp)]
    [InlineData(ApiResumeState.Failed)]
    [InlineData(ApiResumeState.Running)]
    [InlineData(ApiResumeState.Completed)]
    public void PrivateApiActivityDoesNotPublishTitlesDetailsOrErrors(ApiResumeState state)
    {
        const string marker = "ClienteReservado";
        var job = new ApiResumeJob
        {
            Id = "123", ThreadId = "456", State = state, Title = marker, Detail = marker,
            Cwd = marker, Summary = marker, Error = new(marker, marker, marker)
        };
        var safe = ActivityPrivacy.Job(job, true);
        Assert.Equal(job.Id, safe.Id);
        Assert.Equal(job.ThreadId, safe.ThreadId);
        Assert.Equal(job.State, safe.State);
        Assert.DoesNotContain(marker, ApiResumeText.Banner(safe, DateTimeOffset.Now));
        Assert.Null(safe.Summary);
        Assert.Null(safe.Detail);
        Assert.Null(safe.Error);
        Assert.Empty(safe.Cwd);
        Assert.Same(job, ActivityPrivacy.Job(job, false));
        Assert.Equal(marker, job.Title);
    }

    [Fact]
    public void BusyDispatcherReceivesOnlyTheLatestReadingAndRejectsPreviousConfigurations()
    {
        var queue = new Queue<Action>();
        var output = new List<int>();
        var stream = new LatestDispatch(action => { queue.Enqueue(action); return true; }, CancellationToken.None);
        var version = stream.Version;
        foreach (int n in Enumerable.Range(1, 100)) stream.Post(version, () => output.Add(n));
        Assert.Single(queue);
        queue.Dequeue()();
        Assert.Equal([100], output);
        stream.Post(version, () => output.Add(101));
        stream.Invalidate();
        stream.Post(stream.Version, () => output.Add(102));
        stream.Post(version, () => output.Add(103));
        Assert.Single(queue);
        queue.Dequeue()();
        Assert.Equal([100, 102], output);
        stream.Post(stream.Version, () => output.Add(104));
        stream.Invalidate();
        queue.Dequeue()();
        Assert.Equal([100, 102], output);
    }

    [Fact]
    public void RejectedDispatchCanRetryAndUpdatesDuringRenderingAreNotLost()
    {
        var queue = new Queue<Action>();
        bool reject = true;
        var stream = new LatestDispatch(action =>
        {
            if (reject) return false;
            queue.Enqueue(action);
            return true;
        }, CancellationToken.None);
        int n = 0;
        stream.Post(0, () => n = 1);
        reject = false;
        stream.Post(0, () => stream.Post(0, () => n = 2));
        queue.Dequeue()();
        queue.Dequeue()();
        Assert.Equal(2, n);
    }

    [Fact]
    public async Task ClosingWaitsForAnActiveWorkerWithoutReleasingItsProviderOrUpdatingUi()
    {
        var workers = new MonitoringWorkers();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new Queue<Action>();
        var stream = new LatestDispatch(action => { queue.Enqueue(action); return true; }, workers.Token);
        int releases = 0, samples = 0, redraws = 0;
        stream.Post(0, () => redraws++);
        var pending = workers.Run(async ct =>
        {
            started.SetResult();
            await delayed.Task;
            if (!ct.IsCancellationRequested) samples++;
            stream.Post(0, () => redraws++);
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var done = workers.Stop(() => releases++, TimeSpan.Zero);
        Assert.False(done.IsCompleted);
        Assert.Equal(0, releases);
        await workers.Run(_ => { samples++; return Task.CompletedTask; });
        queue.Dequeue()();
        delayed.SetResult();
        await Task.WhenAll(done, pending).WaitAsync(TimeSpan.FromSeconds(5));
        await workers.Stop(() => releases++, TimeSpan.Zero);
        Assert.Equal(1, releases);
        Assert.Equal(0, samples);
        Assert.Equal(0, redraws);
        Assert.Empty(queue);
    }

    [Fact]
    public void DeepSeekDoesNotReuseThePreviousCredentialOrPublishALateResult()
    {
        var cache = new DeepSeekBalanceCache();
        var now = DateTimeOffset.UnixEpoch;
        var first = cache.Read("fake-A", now, out var a);
        Assert.NotNull(a);
        Assert.True(cache.Publish(a.Value, "fake-A", "saldo A", now));
        Assert.Equal("saldo A", cache.Read("fake-A", now.AddSeconds(1), out var none));
        Assert.Null(none);
        Assert.Equal(first, cache.Read("fake-B", now.AddSeconds(2), out var b));
        Assert.NotNull(b);
        Assert.False(cache.Publish(a.Value, "fake-B", "saldo A", now));
        Assert.True(cache.Publish(b.Value, "fake-B", "saldo B", now));
        Assert.Equal("saldo B", cache.Read("fake-B", now.AddMinutes(6), out var refresh));
        Assert.NotNull(refresh);
        Assert.False(cache.Publish(refresh.Value, "fake-C", "saldo B", now));
        Assert.DoesNotContain("saldo B", cache.Read(null, now, out var removed));
        Assert.Null(removed);
        Assert.False(cache.Publish(refresh.Value, null, "saldo B", now));
        Assert.Equal(first, cache.Read("fake-B", now, out var again));
        cache.Invalidate();
        Assert.False(cache.Publish(again!.Value, "fake-B", "saldo antigo", now));
    }

    [Fact]
    public void DeepSeekChangingKeyWhileReadingRejectsAnOldResponseEvenAfterTheNewOneArrives()
    {
        var cache = new DeepSeekBalanceCache();
        var now = DateTimeOffset.UnixEpoch;
        var waiting = cache.Read("fake-A", now, out var first);
        Assert.Equal(waiting, cache.Read("fake-B", now, out var second));
        Assert.True(cache.Publish(second!.Value, "fake-B", "novo", now));
        Assert.False(cache.Publish(first!.Value, "fake-B", "antigo", now));
        Assert.Equal("novo", cache.Read("fake-B", now.AddMinutes(1), out var request));
        Assert.Null(request);
    }

    [Fact]
    public void WinUiUsesThePrivacyProjectionForAccessibleStepsAndPreservesTheQuotaContainer()
    {
        string activity = RepoSource.Read("src", "WinStatusBar", "Views", "BarWindow.Activity.cs");
        Assert.Contains("ActivityPrivacy.Steps(", activity);
        Assert.Contains("ActivityPrivacy.Job(other, privacy)", activity);
        Assert.DoesNotContain("selected?.DisplayTitle", activity);
        string menu = RepoSource.Read("src", "WinStatusBar", "Views", "BarWindow.xaml.cs");
        string body = ApiResumeSourceTests.Body(menu, "private Flyout CreateQuotaFlyout(");
        Assert.DoesNotContain("quota.Content =", body);
        Assert.Contains("details?.Refresh(", body);
        Assert.Contains("resume is not null && ResumeChanged()", body);
    }

    [Fact]
    public void UnchangedTicksDoNotRebuildTheMenuAndAWindowChangeIsLocal()
    {
        var date = DateTimeOffset.UnixEpoch;
        var five = new QuotaWindow(AgentKind.Codex, "5h", 22, date.AddHours(1), 300, date, "test");
        var week = five with { Label = "7d", UsedPercent = 70, WindowMinutes = 10080 };
        var menu = new RenderState();
        var rows = new[] { new RenderState(), new RenderState() };
        int rebuilds = 0;
        var updates = new int[2];
        void Tick(QuotaWindow a, QuotaWindow b)
        {
            if (menu.Changed([a.Kind, a.Label, b.Label])) rebuilds++;
            if (rows[0].Changed([a.UsedPercent, a.ResetsAt])) updates[0]++;
            if (rows[1].Changed([b.UsedPercent, b.ResetsAt])) updates[1]++;
        }
        for (int i = 0; i < 7; i++) Tick(five with { }, week with { });
        Tick(five with { UsedPercent = 23 }, week);
        Assert.Equal(1, rebuilds);
        Assert.Equal([2, 1], updates);
    }
}

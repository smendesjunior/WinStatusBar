using System.Text.Json;
using WinStatusBar.Core.Settings;
using WinStatusBar.Services;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Codex;
using WinStatusBar.Core.Ai.Codex.ApiResume;
using Xunit;
using static WinStatusBar.Tests.CodexResumeCommandTests;

namespace WinStatusBar.Tests;

public class ApiResumeSafetyTests
{
    private static ApiResumeSupervisor Restart(Supervisor t) => new(t.Host, t.Launcher, t.Store) { ManualTicks = true };

    [Theory]
    [InlineData("remove")]
    [InlineData("back")]
    [InlineData("disable")]
    [InlineData("key")]
    [InlineData("stale")]
    [InlineData("error")]
    public async Task RecheckAtLaunchAfterAsyncModelCheck(string change)
    {
        using var t = new Supervisor();
        t.Host.PendingModel = new(TaskCreationOptions.RunContinuationsAsynchronously);
        t.Sup.Enqueue([Stop()], false);
        var step = t.Tick();
        Assert.Single(t.Host.ModelChecks);
        var now = t.Host.Now;
        switch (change)
        {
            case "remove": t.Sup.RemoveFromQueue(t.Job().Id); break;
            case "back": t.Host.CodexQuota = CodexQuotaBlockTests.Snapshot(now, CodexQuotaBlockTests.Official(now, true), used7d: 10); break;
            case "disable": t.Host.Enabled = false; break;
            case "key": t.Host.Key = null; break;
            case "stale": t.Host.Now = now.AddHours(2); break;
            case "error": t.Host.CodexQuota = new() { Access = t.Host.CodexQuota!.Access, Error = "erro" }; break;
        }
        t.Host.PendingModel.SetResult(new(ModelCheckResult.Ok, "org", null, now));
        await step;
        Assert.Empty(t.Launcher.Starts);
        if (change == "remove") Assert.Equal(ApiResumeState.Removed, t.Job().State);
        if (change == "back") Assert.Equal(ApiResumeState.QuotaBackWaitingUser, t.Job().State);
    }

    [Fact]
    public async Task DisabledPausesOnlyPendingAndRefusesNewWork()
    {
        using var t = new Supervisor();
        t.Sup.Enqueue([Stop(), Supervisor.StopB()], false);
        await t.Tick();
        t.Host.Enabled = false;
        t.Sup.Stop(t.JobOf(Id1).Id);
        await t.Tick();
        Assert.Single(t.Host.Interrupts);
        t.Launcher.Exit();
        await t.Tick();
        Assert.Single(t.Launcher.Starts);
        Assert.Equal(0, t.Sup.Enqueue([Stop()], false));
        t.Host.Enabled = true;
        await t.Tick();
        Assert.Equal(2, t.Launcher.Starts.Count);
    }

    [Fact]
    public async Task StoreFailureNeverStartsWorker()
    {
        using var t = new Supervisor();
        t.Sup.Enqueue([Stop()], false);
        using (new FileStream(t.Store.JobsFile, FileMode.Open, FileAccess.Read, FileShare.None))
            await t.Tick();
        Assert.Empty(t.Launcher.Starts);
    }

    [Fact]
    public async Task MissingIdentityCannotFreeQueue()
    {
        using var t = new Supervisor();
        var job = ApiResumeStoreTests.Job(ApiResumeState.Starting);
        t.Store.Save([job]);
        await t.Sup.StartAsync(default);
        t.Sup.Enqueue([Supervisor.StopB()], true);
        await t.Tick();
        Assert.True(t.JobOf(Id1).IsActive);
        Assert.Empty(t.Launcher.Starts);
    }

    [Fact]
    public async Task DamagedRegistryPreservesWorkerAndFilesThroughTwoRestarts()
    {
        using var t = new Supervisor();
        t.Sup.Enqueue([Stop()], false);
        await t.Tick();
        var id = t.Job().Id;
        string events = t.Store.EventsFile(id);
        t.Launcher.Emit("""{"type":"turn.started"}""");
        File.WriteAllText(t.Store.JobsFile, "{");
        var first = Restart(t);
        await first.StartAsync(default);
        var second = Restart(t);
        await second.StartAsync(default);
        Assert.True(File.Exists(events));
        Assert.Equal(t.Launcher.Last.Pid, Assert.Single(second.Jobs).Pid);
        Assert.Equal(0, second.Enqueue([Stop()], true));
        Assert.Single(t.Launcher.Starts);
    }

    [Fact]
    public async Task AppTurnBeforePollDoesNotBecomeThePaidTurn()
    {
        using var t = new Supervisor();
        t.Sup.Enqueue([Stop()], false);
        await t.Tick();
        t.Launcher.Emit($$"""{"type":"thread.started","thread_id":"{{Id1}}"}""");
        t.Launcher.Emit("""{"type":"turn.started"}""");
        t.Launcher.Emit("""{"type":"turn.failed","error":{"message":"stream disconnected"}}""");
        t.Launcher.Exit();
        t.Host.Tail = Supervisor.Tail(RolloutVerdict.Completed, "app", t.Host.Now.AddSeconds(1));
        await t.Tick(TimeSpan.FromSeconds(5));
        Assert.Equal(ApiResumeState.Failed, t.Job().State);
        Assert.Null(t.Job().ApiTurnId);
        t.Sup.Retry(t.Job().Id);
        await t.Tick();
        Assert.Single(t.Launcher.Starts);
    }

    [Fact]
    public async Task StopSurvivesImmediateExitWithoutTick()
    {
        using var t = new Supervisor();
        t.Sup.Enqueue([Stop()], false);
        await t.Tick();
        t.Sup.Stop(t.Job().Id);
        await t.Sup.ShutdownAsync();
        Assert.Equal(ApiResumeState.Stopping, Assert.Single(t.Store.Load()).State);
        var again = Restart(t);
        await again.StartAsync(default);
        await again.TickAsync();
        Assert.Single(t.Host.Interrupts);
        Assert.Single(t.Launcher.Starts);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("shell_environment_policy.exclude = ['NO_*'")]
    [InlineData("shell_environment_policy.exclude = [123]")]
    [InlineData("profile='work'\n[profiles.work]\nforced_login_method = 'chatgpt'")]
    public async Task UnknownOrRestrictiveConfigBlocksLaunch(string? config)
    {
        using var t = new Supervisor();
        t.Host.ConfigUnreadable = config is null;
        t.Host.Config = config;
        t.Sup.Enqueue([Stop()], false);
        await t.Tick();
        Assert.Empty(t.Launcher.Starts);
        Assert.Equal(ApiResumeState.Blocked, t.Job().State);
    }

    [Fact]
    public void KeepsRootAndActiveProfileExclusions()
    {
        var facts = CodexResumeCommand.ReadConfig("""
            profile = 'a.b'
            shell_environment_policy.exclude = ['ONE']
            [profiles."a.b".shell_environment_policy]
            exclude = [
                "TWO", # comentario
                'THREE'
            ]
            [profiles.other.shell_environment_policy]
            exclude = ['OTHER']
            """);
        Assert.Equal(["ONE", "TWO", "THREE"], facts.EnvExcludes);
    }

    [Fact]
    public async Task ScanReachesThread205()
    {
        using var t = new Supervisor();
        string path = CodexQuotaStopsTests.WriteRollout(t.Root, CodexQuotaStopsTests.Id,
            CodexQuotaStopsTests.Meta(), CodexQuotaStopsTests.Started("t1"), CodexQuotaStopsTests.Context("t1"), CodexQuotaStopsTests.QuotaEnd());
        int page = 0;
        var result = await CodexQuotaStops.ScanAsync(t.Root, (_, _) =>
        {
            page++;
            var items = Enumerable.Range(1, page == 5 ? 4 : 50)
                .Select(i => CodexQuotaStopsTests.Item($"fake-{page}-{i}", source: "exec")).ToList();
            if (page == 5) items.Add(CodexQuotaStopsTests.Item(CodexQuotaStopsTests.Id, path: path));
            return Task.FromResult(CodexQuotaStopsTests.Page(items, page < 5 ? page.ToString() : null));
        }, CodexQuotaStopsTests.Now, default);
        Assert.Single(result.Stops);
        Assert.Equal(5, page);
    }

    [Fact]
    public void CreditExpirationDoesNotCountAsUsage()
    {
        var before = new DashboardSnapshot([], 5, At.AddMinutes(1), At) { OrganizationId = "org" };
        Assert.Null(DashboardMetrics.SpendSince(before, before with { Updated = At.AddMinutes(2), Balance = 1 }, At));
    }

    [Fact]
    public void SelectedProfileWinsAndRemovingItDoesNotReenableLegacy()
    {
        using var t = new Supervisor();
        string file = Path.Combine(t.Root, "legacy.dpapi");
        File.WriteAllText(file, OpenAiApiKey.ToProtectedHex("legacy"));
        var settings = new AppSettings();
        var a = new CustomApi { BaseUrl = "https://api.openai.com/v1", Resource = "WinStatusBar.CommandApi.a" };
        var b = new CustomApi { BaseUrl = "https://api.openai.com/v1", Resource = "WinStatusBar.CommandApi.b" };
        Assert.Equal("legacy", OpenAiApiKey.Resolve(settings, _ => "vault", file));
        settings.CustomApis.AddRange([a, b]);
        Assert.Null(OpenAiApiKey.Resolve(settings, _ => "vault", file));
        settings.ApiCredentialResource = b.Resource;
        Assert.Equal("b", OpenAiApiKey.Resolve(settings, api => api == b ? "b" : "a", file));
        Assert.Null(OpenAiApiKey.Resolve(settings, _ => null, file));
        OpenAiApiKey.RetireLegacy(file);
        settings.CustomApis.Clear();
        Assert.Null(OpenAiApiKey.Resolve(settings, _ => "vault", file));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task UnknownProcessNeverGetsASignalOrReleasesOtherWork()
    {
        using var t = new Supervisor();
        t.Sup.Enqueue([Stop()], false);
        await t.Tick();
        t.Launcher.DenyQuery = true;
        t.Sup.Stop(t.Job().Id);
        t.Sup.Enqueue([Supervisor.StopB()], true);
        var restart = Restart(t);
        await restart.StartAsync(default);
        await restart.TickAsync();
        Assert.Empty(t.Host.Interrupts);
        Assert.Single(t.Launcher.Starts);
        Assert.True(restart.Jobs.Single(j => j.ThreadId == Id1).IdentityUnknown);
        t.Launcher.DenyQuery = false;
        t.Launcher.Created[t.Launcher.Last.Pid] = t.Host.Now.AddTicks(1);
        await restart.TickAsync();
        Assert.Empty(t.Host.Interrupts);
        Assert.Equal(0, t.Launcher.Kills);
    }

    [Fact]
    public void DetachmentMustBeConfirmedBeforeReleasingChild()
    {
        Assert.False(DetachedProcess.Detached(true, true));
        Assert.False(DetachedProcess.Detached(false, false));
        Assert.True(DetachedProcess.Detached(true, false));
        var args = ConsoleInterrupt.HelperArgs(123, At, @"C:\dir\codex.exe");
        Assert.True(ConsoleInterrupt.TryParse(args, out _, out _, out var image));
        Assert.Equal(@"C:\dir\codex.exe", image);
    }

    [Fact]
    public async Task FailedPidPersistenceAbortsBeforePaidCode()
    {
        using var t = new Supervisor();
        t.Sup.Enqueue([Stop()], false);
        FileStream? held = null;
        t.Launcher.BeforeRegister = () => held = new FileStream(t.Store.JobsFile, FileMode.Open, FileAccess.Read, FileShare.None);
        try { await t.Tick(); }
        finally { held?.Dispose(); }
        Assert.Empty(t.Launcher.Starts);
        Assert.Empty(t.Launcher.Alive);
        Assert.True(t.Job().IsFinished);
    }

    [Fact]
    public async Task ResultAckSurvivesRestartWhileQuotaIsBack()
    {
        using var t = new Supervisor();
        t.Sup.Enqueue([Stop()], false);
        await t.Tick();
        t.Host.CodexQuota = CodexQuotaBlockTests.Snapshot(t.Host.Now, CodexQuotaBlockTests.Official(t.Host.Now, true), used7d: 10);
        t.Launcher.Emit($$"""{"type":"thread.started","thread_id":"{{Id1}}"}""");
        t.Launcher.Emit("""{"type":"turn.started"}""");
        t.Launcher.Emit("""{"type":"turn.completed"}""");
        t.Launcher.Exit();
        await t.Tick();
        Assert.False(t.Job().Notified); // a confirmação da tentativa ainda não passou pelo laço
        Assert.True(ApiResumeText.ShowSection(false, false, true));
        t.Host.Notices.Clear();
        var again = Restart(t);
        await again.StartAsync(default);
        Assert.Single(t.Host.Notices);
        await again.TickAsync();
        Assert.True(again.Jobs.Single().Notified);
        again.Acknowledge(t.Job().Id);
        Assert.True(t.Store.Load().Single().Dismissed);
        var third = Restart(t);
        await third.StartAsync(default);
        Assert.Single(t.Host.Notices);
    }

    [Theory]
    [InlineData("org", true)]
    [InlineData("other", false)]
    [InlineData(null, false)]
    public async Task AttributionRequiresMatchingOrganizationsAndFreezesAfterThreeHours(string? org, bool matched)
    {
        using var t = new Supervisor();
        DashboardSnapshot Read(decimal amount) => new([], amount, null, t.Host.Now, "Nome") { OrganizationId = org };
        t.Host.Dashboard = Read(10);
        t.Sup.Enqueue([Stop()], false);
        await t.Tick();
        t.Launcher.Exit();
        t.Host.Now = t.Host.Now.AddSeconds(3);
        t.Host.Dashboard = Read(9);
        await t.Tick();
        decimal? expected = matched ? 1m : null;
        Assert.Equal(expected, t.Job().Spend);
        await t.Tick(TimeSpan.FromMinutes(5));
        t.Host.Now = t.Host.Now.AddHours(3);
        t.Host.Dashboard = Read(5);
        await t.Tick();
        Assert.Equal(expected, t.Job().Spend);
        Assert.Equal(1, t.Host.Refreshes);
    }

    [Fact]
    public void MixedDashboardReadingNeverAttributesChargesAndFutureDaysAreIgnored()
    {
        var reading = new DashboardReading();
        string url = "https://api.openai.com/v1/dashboard/";
        reading.Observe(new(url + "billing/credit_grants"), """{"total_available":1}""", "org");
        reading.Observe(new(url + "organization/usage/completions"), """{"data":[]}""", "other");
        var report = reading.Observe(new(url + "organization/costs"), """{"data":[]}""", "org");
        Assert.Null(report!.OrganizationId);
        var today = new ApiUsageDay(At, 0, 0, 1m, 1);
        var before = new DashboardSnapshot([today], null, null, At) { OrganizationId = "org" };
        var after = before with { Days = [today, today with { Date = At.AddDays(1), Cost = 4m }] };
        Assert.Equal(0m, DashboardMetrics.SpendSince(before, after, At, At.AddMinutes(5)));
        Assert.Null(DashboardMetrics.SpendSince(before, after with { ProjectId = "other" }, At));
    }

    [Theory]
    [InlineData("""{"data":[],"nextCursor":42}""")]
    [InlineData("""{"nextCursor":"a"}""")]
    [InlineData("""{"data":[{"id":"x"}]}""")]
    public async Task MalformedScanCannotPromiseNoStops(string response)
    {
        using var t = new Supervisor();
        var scan = await CodexQuotaStops.ScanAsync(t.Root, (_, _) => Task.FromResult(JsonDocument.Parse(response).RootElement.Clone()), At, default);
        Assert.True(scan.Partial);
        Assert.DoesNotContain("Nenhuma", ApiResumeText.Summary(scan.Stops, scan.Partial));
    }

    [Fact]
    public void OnlyAnUnambiguousExecLifecycleCanIdentifyATurn()
    {
        using var t = new Supervisor();
        var job = ApiResumeStoreTests.Job(ApiResumeState.Running);
        string path = CodexQuotaStopsTests.WriteRollout(t.Root, job.ThreadId, CodexQuotaStopsTests.Meta());
        job.RolloutPath = path;
        job.RolloutOffset = new FileInfo(path).Length;
        File.AppendAllText(path, CodexQuotaStopsTests.Started("paid", trigger: "exec") + "\n" +
            CodexQuotaStopsTests.Done("paid", CodexQuotaStopsTests.StopAt) + "\n");
        Assert.Equal("paid", ApiResumeTurn.Read(job, CodexRolloutTail.Read(path)));
        File.AppendAllText(path, CodexQuotaStopsTests.Started("app") + "\n" +
            CodexQuotaStopsTests.Done("app", CodexQuotaStopsTests.StopAt) + "\n");
        Assert.Null(ApiResumeTurn.Read(job, CodexRolloutTail.Read(path)));
    }
}

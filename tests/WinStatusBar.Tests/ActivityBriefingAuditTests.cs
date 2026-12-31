using WinStatusBar.Core.Ai;
using WinStatusBar.Services;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class ActivityBriefingAuditTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("wsb-briefing-").FullName;
    private readonly AgentSession _session = new() { Kind = AgentKind.Codex, Id = "one", TurnId = "turn1", State = AgentState.Running };
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    private bool _enabled = true, _analysis, _paused;
    private int _attempts;
    private CancellationToken _token;
    private readonly TaskCompletionSource<IReadOnlyList<ActivityStep>> _pending = new();

    public ActivityBriefingAuditTests()
    {
        _session.TranscriptPath = Path.Combine(_dir, "test.jsonl");
        File.WriteAllText(_session.TranscriptPath, """
            {"type":"event_msg","timestamp":"2026-12-01T01:00:00Z","payload":{"type":"task_started","turn_id":"turn1"}}
            {"type":"user","message":{"role":"user","content":"Teste local"}}
            """ + "\n");
    }

    private TaskBriefingService Service() => new(() => _session, () => _enabled, () => 0)
    {
        CacheDirectory = _dir, UtcNow = () => _now, AnalysisRunning = _ => _analysis, SkipInference = _ => _paused,
        Infer = (_, _, ct) => { _token = ct; _attempts++; return _pending.Task; }
    };

    [Theory]
    [InlineData("disabled")]
    [InlineData("analysis")]
    [InlineData("quota")]
    [InlineData("turn")]
    public async Task InFlightInferenceIsCancelledAndCannotPublish(string reason)
    {
        using var service = Service();
        await service.Refresh();
        Assert.Equal(1, _attempts);
        _enabled = reason != "disabled";
        _paused = reason == "quota";
        _analysis = reason == "analysis";
        if (reason == "turn") _session.TurnId = "turn2";
        await service.Refresh();
        Assert.True(_token.IsCancellationRequested);
        _pending.SetResult([new("Obsoleto", "completed")]);
        await service.Refresh();
        Assert.Equal(1, _attempts);
        Assert.Empty(service.Current.Steps);
        Assert.Empty(Directory.EnumerateFiles(_dir, "*.plan.json"));
    }

    [Fact]
    public async Task ChangedEvidenceDiscardsLateResult()
    {
        using var service = Service();
        await service.Refresh();
        _session.Caption = "Mudou";
        _pending.SetResult([new("Antigo", "completed")]);
        await service.Refresh();
        Assert.Empty(service.Current.Steps);
        Assert.Empty(Directory.EnumerateFiles(_dir, "*.plan.json"));
    }

    [Fact]
    public async Task NativeBriefingNeverCrossesTurnsEvenIfTranscriptLags()
    {
        using var service = Service();
        const string plan = """{"type":"event_msg","payload":{"type":"plan_updated","plan":[{"step":"Etapa","status":"completed"}]}}""";
        File.AppendAllText(_session.TranscriptPath!, plan + "\n");
        await service.Refresh();
        Assert.Single(service.Current.Steps);
        _session.TurnId = "turn2";
        Assert.False(service.Current.Matches(_session));
        await service.Refresh();
        Assert.Empty(service.Current.Steps);
        Assert.Null(service.Current.StartedAt);
        File.AppendAllText(_session.TranscriptPath!, """
            {"type":"event_msg","timestamp":"2026-12-01T02:00:00Z","payload":{"type":"task_started","turn_id":"turn2"}}
            """ + "\n" + plan.Replace("Etapa", "Segunda") + "\n");
        await service.Refresh();
        Assert.True(service.Current.Matches(_session));
        Assert.Equal("Segunda", Assert.Single(service.Current.Steps).Text);
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T02:00:00Z"), service.Current.StartedAt);
    }

    [Fact]
    public async Task AttemptsAndGlobalGapSurviveTurnsFailuresAndRestart()
    {
        _pending.SetResult([]);
        for (int i = 0; i < 13; i++)
        {
            _session.TurnId = "turn" + (i + 1);
            if (i > 0) File.AppendAllText(_session.TranscriptPath!, $$$"""
                {"type":"event_msg","payload":{"type":"task_started","turn_id":"{{{_session.TurnId}}}"}}
                """ + "\n");
            using var service = Service();
            await service.Refresh();
            await service.Refresh();
            Assert.Equal(Math.Min(12, i + 1), _attempts);
            if (i == 0)
            {
                int otherAttempts = 0;
                using var other = new TaskBriefingService(() => new() { Kind = AgentKind.Codex, Id = "other",
                    State = AgentState.Running, TurnId = "turn1", TranscriptPath = _session.TranscriptPath }, () => true, () => 0)
                {
                    CacheDirectory = _dir, UtcNow = () => _now, AnalysisRunning = _ => false,
                    Infer = (_, _, _) => { otherAttempts++; return _pending.Task; }
                };
                await other.Refresh();
                Assert.Equal(0, otherAttempts);
            }
            _now = _now.AddMinutes(11);
        }
    }

    [Fact]
    public async Task CancelledAttemptStillEnforcesGlobalGapAfterRestart()
    {
        using (var first = Service())
        {
            await first.Refresh();
            _enabled = false;
            await first.Refresh();
            Assert.True(_token.IsCancellationRequested);
        }
        _pending.SetResult([]);
        _enabled = true;
        _now = _now.AddMinutes(9);
        using var second = Service();
        await second.Refresh();
        Assert.Equal(1, _attempts);
        _now = _now.AddMinutes(1);
        await second.Refresh();
        Assert.Equal(2, _attempts);
    }

    [Fact]
    public async Task OldPlanCleanupPreservesSelectedConversationAndAttempts()
    {
        string selected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("Codex:one"u8));
        string Plan(string hash) => Path.Combine(_dir, hash + ".plan.json");
        string expired = Plan(new string('A', 64));
        string budget = Path.Combine(_dir, "attempts.json");
        foreach (string file in new[] { expired, Plan(selected), budget, Plan("unrelated") })
        {
            File.WriteAllText(file, "{}");
            File.SetLastWriteTimeUtc(file, _now.AddDays(-91).UtcDateTime);
        }
        _enabled = false;
        using var service = Service();
        await service.Refresh();
        Assert.False(File.Exists(expired));
        Assert.True(File.Exists(Plan(selected)));
        Assert.True(File.Exists(Plan("unrelated")));
        Assert.True(File.Exists(budget));
    }

    [Fact]
    public void InferredProgressReservesCompletionWhileActive()
    {
        var steps = Enumerable.Repeat(new ActivityStep("Etapa", "completed"), 5).ToList();
        Assert.Equal(99, ActivityProgress.From(steps, inferred: true, active: true).Percent);
        Assert.Equal(100, ActivityProgress.From(steps, inferred: true, active: false).Percent);
        Assert.Equal(100, ActivityProgress.From(steps, inferred: false, active: true).Percent);
    }

    [Fact]
    public async Task ResponseChecklistIsInformationalAndBounded()
    {
        var api = new ApiActivityProvider();
        string run = api.Begin("one", "api", "example", null);
        api.ObserveResponse("one", run, "Exemplo\n- [x] Uma\n- [x] Duas\n- [x] Três");
        using var service = new TaskBriefingService(() => api.Sessions.Single(), () => false, () => 0);
        await service.Refresh();
        Assert.Empty(service.Current.Steps);
        Assert.Equal(3, service.Current.ResponseSteps.Count);
        api.ObserveResponse("one", run, "- [x] " + new string('a', 200_000));
        Assert.Empty(api.Sessions.Single().ResponseSteps);
    }

    [Fact]
    public void ReadingApiSessionsDropsOnlyExpiredInactiveRequests()
    {
        var api = new ApiActivityProvider { Now = () => _now };
        var run = api.Begin("one", "api", "example", null);
        api.Begin("two", "api", "example", null);
        api.End("one", run, false, null);
        _now = _now.AddHours(13);
        Assert.Equal("api:two", Assert.Single(api.Sessions).Id);
    }

    public void Dispose() => Directory.Delete(_dir, true);
}

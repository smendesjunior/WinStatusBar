using System.Text.Json;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Codex;
using WinStatusBar.Core.Ai.Codex.ApiResume;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class CodexAuditTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"rollout-2026-12-01T00-00-00-{Guid.NewGuid()}.jsonl");
    private static readonly DateTimeOffset Epoch = DateTimeOffset.Parse("2026-12-01T00:00:00Z");
    private const string Meta = """{"type":"session_meta","payload":{"originator":"codex_exec"}}""" + "\n";
    private static string Start(string turn, int minute = 0) => JsonSerializer.Serialize(new
    {
        timestamp = Epoch.AddMinutes(minute), type = "event_msg", payload = new { type = "task_started", turn_id = turn }
    }) + "\n";
    private static string Plan(string step) => JsonSerializer.Serialize(new
    {
        type = "response_item", payload = new { type = "function_call", name = "update_plan",
            arguments = JsonSerializer.Serialize(new { plan = new[] { new { step, status = "in_progress" } } }) }
    }) + "\n";
    private void Replace(string text)
    {
        string next = _file + ".new";
        File.WriteAllText(next, text);
        File.SetLastWriteTimeUtc(next, File.GetLastWriteTimeUtc(_file));
        File.Move(next, _file, true);
    }

    [Fact]
    public void DigestSkipsAnOversizedUnfinishedLineAndKeepsSmallPlans()
    {
        File.WriteAllText(_file, Plan("Antes") + new string('x', 5 * 1024 * 1024));
        var first = ActivityDigest.Read(_file);
        Assert.Equal("Antes", Assert.Single(first.Steps).Text);
        Assert.True(first.Partial);
        File.AppendAllText(_file, "abc");
        Assert.True(ActivityDigest.Read(_file).Partial);
        Assert.Equal(3, ActivityDigest.LastBytesRead);
        File.AppendAllText(_file, "\r\n" + Plan("Depois"));
        Assert.Equal("Depois", Assert.Single(ActivityDigest.Read(_file).Steps).Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n{}\n")]
    public void ReplacementWithSameTimestampRebuildsStateAndDeletionInvalidatesIt(string extra)
    {
        using var provider = new CodexProvider();
        File.WriteAllText(_file, Start("A", 5) + Plan("Antes"));
        provider.ReadFile(_file, true);
        Assert.Equal("Antes", Assert.Single(ActivityDigest.Read(_file).Steps).Text);
        Assert.Equal("A", CodexRolloutTail.Read(_file)!.LastTurnId);
        Replace(Start("B", 1) + Plan("Agora") + extra);
        provider.ReadFile(_file, false);
        Assert.Equal("B", Assert.Single(provider.Sessions).TurnId);
        Assert.Equal("Agora", Assert.Single(ActivityDigest.Read(_file).Steps).Text);
        Assert.Equal("B", CodexRolloutTail.Read(_file)!.LastTurnId);
        File.Delete(_file);
        provider.ReadFile(_file, false);
        Assert.Empty(provider.Sessions);
        Assert.False(ActivityDigest.Read(_file).HasTranscript);
        Assert.Null(CodexRolloutTail.Read(_file));
    }

    [Fact]
    public void InPlaceRewriteAndTruncateResetPreviousTurn()
    {
        using var provider = new CodexProvider();
        File.WriteAllText(_file, Start("A", 5));
        provider.ReadFile(_file, true);
        File.WriteAllText(_file, Start("B", 2) + "{}\n");
        provider.ReadFile(_file, false);
        Assert.Equal("B", Assert.Single(provider.Sessions).TurnId);
        File.WriteAllText(_file, "");
        provider.ReadFile(_file, false);
        Assert.Empty(provider.Sessions);
    }

    [Fact]
    public void ExecProcessLookupCannotInterruptTheNextTurn()
    {
        using var provider = new CodexProvider();
        File.WriteAllText(_file, Meta + Start("antigo"));
        provider.ReadFile(_file, true);
        provider.ExecProcessStarts = () =>
        {
            File.AppendAllText(_file, Start("novo", 5));
            provider.ReadFile(_file, false);
            return [];
        };
        provider.Expire(Epoch.AddMinutes(5));
        var session = Assert.Single(provider.Sessions);
        Assert.Equal("novo", session.TurnId);
        Assert.Equal(AgentState.Running, session.State);
    }

    [Fact]
    public void AProcessResumingAnotherThreadDoesNotMaskADeadExec()
    {
        string other = Guid.NewGuid().ToString();
        string cmd = $@"C:\fake\codex.exe exec --json -C ""C:\Fake Project"" resume {other} -- continue";
        var run = CodexExecProcesses.Describe(41, Epoch.AddHours(-1), cmd);
        Assert.Equal(other, run.ThreadId);
        using var provider = new CodexProvider { ExecProcesses = () => [run] };
        File.WriteAllText(_file, Meta + Start("B"));
        provider.ReadFile(_file, true);
        provider.Expire(Epoch.AddMinutes(4));
        Assert.Equal(AgentState.Interrupted, Assert.Single(provider.Sessions).State);
    }

    [Fact]
    public void OnceIdentifiedAnExecIsNotKeptAliveByAnUnrelatedOrRecycledPid()
    {
        string id = CodexParsers.ThreadIdFromRolloutPath(_file)!;
        var runs = new[] { new CodexExecProcesses.Run(12, Epoch.AddSeconds(-2), id) };
        using var provider = new CodexProvider { ExecProcesses = () => runs };
        File.WriteAllText(_file, Meta + Start("B"));
        provider.ReadFile(_file, true);
        provider.Expire(Epoch.AddMinutes(4));
        Assert.Equal(AgentState.Running, Assert.Single(provider.Sessions).State);
        runs = [new(12, Epoch.AddMinutes(2), null), new(14, Epoch.AddHours(-5), null)];
        provider.Expire(Epoch.AddMinutes(5));
        Assert.Equal(AgentState.Interrupted, Assert.Single(provider.Sessions).State);
    }

    [Fact]
    public void MalformedQuotaValuesAreUnavailableAndCannotAuthorizeACredit()
    {
        using var doc = JsonDocument.Parse("""
        {"rateLimits":{"primary":{"usedPercent":1e3000},"secondary":{"usedPercent":5,"resetsAt":9223372036854775807}},
         "rateLimitResetCredits":{"availableCount":true,"credits":[null,{"status":"available","id":"x","expiresAt":-9223372036854775808}]},
         "rateLimitUpsell":{"resetAt":9223372036854775807}}
        """);
        var snapshot = CodexParsers.ParseRateLimits(doc.RootElement, "t", Epoch)!;
        Assert.Null(snapshot.Primary);
        Assert.Null(snapshot.Secondary!.ResetsAt);
        Assert.Null(snapshot.Access!.BannerResetAt);
        Assert.Null(snapshot.ResetCreditsAvailable);
        Assert.False(Assert.Single(snapshot.ResetCredits).CanConsume(Epoch));
    }

    [Fact]
    public void PreservesAnExplicitWindowName()
    {
        var json = JsonSerializer.SerializeToElement(new { secondary = new { window_minutes = 150, label = "Por modelo", used_percent = 25 } });
        var q = CodexParsers.ParseRateLimits(json, "t", Epoch)!;
        Assert.Equal("Por modelo", q.Secondary!.Label);
        Assert.Equal("Por modelo 75 %", QuotaService.Summary(q, true, Epoch));
    }

    [Fact]
    public void ChangedEventsFileReplaysWithoutEarlierSummaryOrTurn()
    {
        var job = new ApiResumeJob();
        const string first = """{"type":"turn.started","turn_id":"A"}""" + "\n";
        const string second = """{"type":"turn.started","turn_id":"B"}""" + "\n";
        File.WriteAllText(_file, first);
        Assert.Equal("A", Assert.Single(CodexExecEvents.ReadNew(_file, job)).TurnId);
        job.Summary = "A";
        job.TurnStarted = true;
        Replace(second);
        Assert.Equal("B", Assert.Single(CodexExecEvents.ReadNew(_file, job)).TurnId);
        Assert.Null(job.Summary);
        Assert.False(job.TurnStarted);
        Assert.Empty(CodexExecEvents.ReadNew(_file, job));
        File.Delete(_file);
        Assert.Empty(CodexExecEvents.ReadNew(_file, job));
        Assert.Equal(0, job.EventsOffset);
    }

    [Fact]
    public void MalformedLimitsAndPlanDoNotPreventLaterEvents()
    {
        using var provider = new CodexProvider();
        const string bad = """{"type":"event_msg","payload":{"type":"token_count","rate_limits":{"primary":{"used_percent":7,"resets_at":9223372036854775807},"rateLimitResetCredits":{"availableCount":"a","credits":[null,{"expiresAt":-9223372036854775808}]},"rateLimitUpsell":{"resetAt":9223372036854775807}}}}""";
        const string plan = """{"type":"response_item","payload":{"type":"function_call","name":"update_plan","arguments":"[]"}}""";
        const string end = """{"type":"event_msg","payload":{"type":"task_complete","error":{"codex_error_info":{"usage_limit_exceeded":{}}}}}""";
        File.WriteAllText(_file, Start("A") + bad + "\n" + plan + "\n" + end + "\n");
        Assert.True(provider.ReadFile(_file, true));
        Assert.Equal(AgentState.Interrupted, Assert.Single(provider.Sessions).State);
        Assert.Equal(RolloutVerdict.QuotaStop, CodexRolloutTail.Read(_file)!.Verdict);
        Assert.Null(CodexParsers.PlanProgress("[]"));
        Assert.Null(CodexRolloutTail.Analyze([], """{"type":"session_meta","payload":[]}""").ThreadId);
    }

    [Theory]
    [InlineData(30, "30min")]
    [InlineData(90, "1h30min")]
    [InlineData(2160, "1d12h")]
    public void PeriodLabelPreservesTheWholeDuration(int minutes, string label)
    {
        var json = JsonSerializer.SerializeToElement(new { secondary = new { window_minutes = minutes, used_percent = 5 } });
        var quota = CodexParsers.ParseRateLimits(json, "t")!;
        Assert.Equal(label, quota.Secondary!.Label);
        Assert.Equal($"{label} 95 %", QuotaService.Summary(quota, true, Epoch));
        Assert.Equal(CodexBlockCause.RateLimitReached, CodexQuotaText.Cause(
            new QuotaSnapshot { Secondary = quota.Secondary with { UsedPercent = 100 } }, Epoch));
    }

    [Fact]
    public void ExpiredRingsHaveNoValueAndNoInventedReset()
    {
        var window = new QuotaWindow(AgentKind.Codex, "5h", 42, Epoch, 300, Epoch.AddMinutes(-1), "t");
        Assert.Null(QuotaService.Value(window, true, Epoch));
        Assert.Null(QuotaService.Value(window, false, Epoch));
        var hub = RepoSource.Read("src", "WinStatusBar", "Services", "MonitoringHub.cs");
        Assert.DoesNotContain("w.IsExpired(now) ? 0 : w.UsedPercent", hub);
        Assert.DoesNotContain("R(\"7 dias\", quota?.Secondary)", hub);
    }

    [Fact]
    public void CreditsAndExtraLimitsAreIndependentOfPrimaryWindows()
    {
        using var json = JsonDocument.Parse("""
            {"ordinaryUsageAllowed":false,"rateLimits":{"credits":{"hasCredits":true,"balance":"11"}},
             "rateLimitsByLimitId":{"custom":{"primary":{"usedPercent":8,"windowDurationMins":30}}},
             "rateLimitResetCredits":{"availableCount":1,"credits":[{"id":"id","status":"available"}]}}
            """);
        var q = CodexParsers.ParseRateLimits(json.RootElement, "t")!;
        Assert.False(q.HasWindows);
        Assert.True(q.Access!.Blocks);
        Assert.Equal("custom · 30min", Assert.Single(q.AdditionalWindows).Label);
        Assert.Equal(1, q.ResetCreditsAvailable);
        Assert.Contains("11", q.CreditsText);
        Assert.Contains("q?.HasQuotaDetails", RepoSource.Read("src", "WinStatusBar", "Views", "QuotaDetailsView.cs"));
    }

    public void Dispose()
    {
        File.Delete(_file);
        File.Delete(_file + ".new");
    }
}

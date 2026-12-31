using System.Text;
using System.Text.Json.Nodes;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Claude;
using WinStatusBar.Core.Integration;
using WinStatusBar.Core.Ipc;
using Xunit;

namespace WinStatusBar.Tests;

public class ClaudeIntegrationRegressionTests
{
    private const string Collector = @"C:\Fixture\WinStatusBar.Collector.exe";
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-01-10T10:00:00Z");
    private static EventMessage Hook(string evt, int seq, string id = "test") =>
        new() { Event = evt, SessionId = id, Timestamp = Start.AddSeconds(seq).ToUnixTimeMilliseconds(), Cwd = "project" + seq };

    [Fact]
    public void OldEndAndOldToolCannotRewriteNewSessionOrMetadata()
    {
        using var provider = new ClaudeCodeProvider();
        provider.Apply(Hook("UserPromptSubmit", 4));
        provider.Apply(Hook("SessionEnd", 2));
        var stale = Hook("PreToolUse", 1);
        stale.TranscriptPath = "outdated.jsonl";
        provider.Apply(stale);
        var current = Assert.Single(provider.Sessions);
        Assert.Equal(AgentState.Running, current.State);
        Assert.Equal("project4", current.ProjectDir);
        Assert.Null(current.TranscriptPath);
        Assert.Equal(Start.AddSeconds(4), current.LastStateEvent);
        Assert.Equal(1, provider.EventsReceived);
    }

    [Fact]
    public void TerminalWatermarkCoversUnknownSessionsAndCanBeReopened()
    {
        using var provider = new ClaudeCodeProvider();
        provider.Apply(Hook("PreToolUse", 1));
        provider.Apply(Hook("SessionEnd", 3));
        provider.Apply(Hook("PreToolUse", 2));
        provider.Apply(Hook("PreToolUse", 3));
        provider.Apply(Hook("SessionEnd", 3, "other"));
        provider.Apply(Hook("PreToolUse", 2, "other"));
        var ended = Assert.Single(provider.Sessions);
        Assert.Equal(AgentState.Unknown, ended.State);
        Assert.Equal(Start.AddSeconds(3), ended.LastStateEvent);
        Assert.True(ended.ExecutionEnded);
        provider.Apply(Hook("UserPromptSubmit", 4));
        provider.Apply(Hook("SessionStart", 4, "other"));
        provider.Apply(Hook("PreToolUse", 5, "other"));
        Assert.Equal(2, provider.Sessions.Count);
        Assert.All(provider.Sessions, s => Assert.Equal(AgentState.Running, s.State));
    }

    [Fact]
    public void StaleApprovalNeverOverridesLiveWorkInAutomaticMode()
    {
        var old = new AgentSession { Kind = AgentKind.Claude, Id = "a", State = AgentState.WaitingApproval, ObservationStale = true };
        var live = new AgentSession { Kind = AgentKind.Codex, Id = "b", State = AgentState.Running };
        Assert.Same(live, TaskActivityService.ChooseByKey([old, live], "auto", "claude"));
        Assert.Same(old, TaskActivityService.ChooseByKey([old, live], "a", null));
        Assert.Same(old, TaskActivityService.ChooseByKey([old, live], "claude", null));
    }

    [Fact]
    public void BootstrapIsOnlyAnInferenceUntilTheNextHook()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "test.jsonl"), """{"type":"user","sessionId":"test","message":{"content":"test"}}""");
            using var provider = new ClaudeCodeProvider();
            Assert.Equal(1, provider.Bootstrap(TimeSpan.FromMinutes(5), dir.FullName));
            Assert.False(Assert.Single(provider.Sessions).IsWorking);
            provider.Apply(new EventMessage { Event = "PreToolUse", SessionId = "test" });
            Assert.True(Assert.Single(provider.Sessions).IsWorking);
            provider.Apply(new EventMessage { Event = "SessionEnd", SessionId = "test" });
            Assert.Equal(0, provider.Bootstrap(TimeSpan.FromMinutes(5), dir.FullName));
        }
        finally { dir.Delete(true); }
    }

    private static EventMessage Status(int seq, double? five, double? seven) =>
        new() { SessionId = "test", Kind = "statusline", Event = "StatusLine",
            Timestamp = Start.AddSeconds(seq).ToUnixTimeMilliseconds(), FiveHourUsed = five, SevenDayUsed = seven };

    [Fact]
    public void QuotaKeepsPerWindowObservationAndSourceAcrossRestart()
    {
        var dir = Directory.CreateTempSubdirectory();
        string file = Path.Combine(dir.FullName, "quota.json");
        try
        {
            using (var provider = new ClaudeCodeProvider(file))
            {
                var api = Status(2, 12, 43);
                api.QuotaSource = "account";
                provider.Apply(api);
                provider.Apply(Status(1, 1, null));
                Assert.Equal(12, provider.Quota!.Primary!.UsedPercent);
                Assert.Equal(43, provider.Quota.Secondary!.UsedPercent);
                provider.Apply(Status(4, 29, null));
                provider.Apply(Status(3, null, 101));
                var invalid = Status(5, 0, 0);
                invalid.FiveHourResetsAt = long.MaxValue;
                invalid.SevenDayResetsAt = -1;
                provider.Apply(invalid);
            }
            using var reopened = new ClaudeCodeProvider(file);
            Assert.Equal(Start.AddSeconds(4), reopened.Quota!.ObservedAt);
            Assert.Equal(29, reopened.Quota.Primary!.UsedPercent);
            Assert.Equal(43, reopened.Quota.Secondary!.UsedPercent);
            Assert.Equal("account", reopened.Quota.Secondary.Source);
            Assert.Equal(Start.AddSeconds(2), reopened.Quota.Secondary.ObservedAt);
            reopened.Apply(Status(3, 15, 47));
            Assert.Equal(29, reopened.Quota.Primary.UsedPercent);
            Assert.Equal(47, reopened.Quota.Secondary!.UsedPercent);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void InvalidStatusLineValuesNeverClearAValidQuota()
    {
        using var provider = new ClaudeCodeProvider();
        provider.Apply(Status(1, 20, 40));
        var newer = ClaudeEventExtractor.FromStatusLine("""
            {"session_id":"test","rate_limits":{"five_hour":{"used_percentage":12,"resets_at":"bad"},"seven_day":{"used_percentage":123}}}
            """)!;
        newer.Timestamp = Start.AddSeconds(2).ToUnixTimeMilliseconds();
        provider.Apply(newer);
        Assert.Equal(20, provider.Quota!.Primary!.UsedPercent);
        Assert.Equal(40, provider.Quota.Secondary!.UsedPercent);
    }

    [Fact]
    public void InvalidEnvelopeNeverCountsAsProviderActivity()
    {
        using var provider = new ClaudeCodeProvider();
        provider.Apply(new EventMessage());
        provider.Apply(new EventMessage { Event = "Stop", SessionId = "s", Version = 2 });
        provider.Apply(new EventMessage { Event = "Stop", SessionId = "s", Timestamp = long.MaxValue });
        Assert.Empty(provider.Sessions);
        Assert.Null(provider.LastEventAt);
        Assert.Equal(0, provider.EventsReceived);
    }

    [Fact]
    public void HealthRequiresEachHookOnceAndTheExpectedCollector()
    {
        var settings = ClaudeSettingsMerger.Install(new(), Collector);
        var hooks = settings["hooks"]!.AsObject();
        foreach (var e in ClaudeSettingsMerger.HookEvents.Skip(1)) hooks.Remove(e);
        Assert.False(ClaudeSettingsMerger.IsInstalled(settings));
        ClaudeSettingsMerger.Install(settings, Collector);
        Assert.True(ClaudeSettingsMerger.IsInstalled(settings));
        var stop = settings["hooks"]!["Stop"]!.AsArray();
        stop.Add(stop[0]!.DeepClone());
        Assert.False(ClaudeSettingsMerger.IsInstalled(settings));
        ClaudeSettingsMerger.Install(settings, Collector);
        settings["hooks"]!["Stop"]![0]!["hooks"]![0]!["command"] = "C:/old/WinStatusBar.Collector.exe";
        Assert.False(ClaudeSettingsMerger.IsInstalled(settings));
        ClaudeSettingsMerger.Install(settings, Collector);
        Assert.True(ClaudeSettingsMerger.IsInstalled(settings));
        string once = settings.ToJsonString();
        ClaudeSettingsMerger.Install(settings, Collector);
        Assert.Equal(once, settings.ToJsonString());
    }

    [Fact]
    public void ExternalCommandsMentioningCollectorAreNeverRemoved()
    {
        var settings = JsonNode.Parse("""
        {"statusLine":{"type":"command","command":"logger.exe --label WinStatusBar.Collector.exe"},
         "hooks":{"Stop":[{"hooks":[{"type":"command","command":"logger.exe --label WinStatusBar.Collector.exe"},
            {"type":"command","command":"C:/x/RenamedWinStatusBar.Collector.exe"},
            {"type":"command","command":"C:/x/WinStatusBar.Collector.exe --unknown-wrapper"}]}],
            "Other":[{"hooks":[]}]}}
        """)!.AsObject();
        var expected = settings.DeepClone();
        ClaudeSettingsMerger.Install(settings, Collector);
        ClaudeSettingsMerger.Install(settings, Collector);
        ClaudeSettingsMerger.Uninstall(settings);
        Assert.True(JsonNode.DeepEquals(expected, settings));
    }

    [Fact]
    public void UnsafePathUsesPortableLauncherAndRestoresOriginalShellSyntax()
    {
        const string file = @"C:\Fixture App $data\WinStatusBar.Collector.exe";
        var settings = JsonNode.Parse("""
        {"statusLine":{"type":"command","shell":"powershell","command":"& \"C:/Fixture App/status.exe\" --test"}}
        """)!.AsObject();
        var original = settings.DeepClone();
        ClaudeSettingsMerger.Install(settings, file);
        string cmd = settings["statusLine"]!["command"]!.GetValue<string>();
        Assert.StartsWith("powershell.exe -NoProfile ", cmd);
        Assert.DoesNotContain("$data", cmd);
        Assert.True(ClaudeSettingsMerger.IsInstalled(settings, file));
        Assert.False(ClaudeSettingsMerger.IsInstalled(settings, Collector));
        Assert.True(JsonNode.DeepEquals(original["statusLine"], ClaudeSettingsMerger.DecodeOriginal(cmd)));
        ClaudeSettingsMerger.Uninstall(settings);
        Assert.True(JsonNode.DeepEquals(original, settings));
    }

    [Fact]
    public async Task ConcurrentMergesRebaseExternalEditsAndKeepDistinctBackups()
    {
        var dir = Directory.CreateTempSubdirectory();
        string file = Path.Combine(dir.FullName, "settings.json");
        try
        {
            File.WriteAllText(file, """{"a":1}""");
            int edits = 0;
            ClaudeIntegrationInstaller.Modify(file, settings =>
            {
                if (edits++ == 0) File.WriteAllText(file, """{"a":1,"external":true}""");
                return ClaudeSettingsMerger.Install(settings, Collector);
            });
            await Task.WhenAll(Enumerable.Range(0, 2).Select(i => Task.Run(() =>
                ClaudeIntegrationInstaller.Modify(file, settings => { settings["edit" + i] = i; return settings; }))));
            var result = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            Assert.True(result["external"]!.GetValue<bool>());
            Assert.Equal(0, result["edit0"]!.GetValue<int>());
            Assert.Equal(1, result["edit1"]!.GetValue<int>());
            Assert.True(ClaudeSettingsMerger.IsInstalled(result, Collector));
            Assert.Equal(3, dir.GetFiles("settings.json.winstatusbar-backup-*").Length);
            Assert.Empty(dir.GetFiles("*.tmp"));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task PipeRejectsOversizeOrIncompleteEnvelopesAndRecoversAfterAnError()
    {
        using var pipe = new EventPipeServer();
        int deliveries = 0;
        pipe.MessageReceived += _ => deliveries++;
        const string good = """{"v":1,"src":"claude","kind":"hook","event":"Stop","sid":"s","ts":1768042800000}""";
        static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text));
        foreach (string bad in new[] { "{}", "\\", good.Replace("\"v\":1", "\"v\":2"), good.Replace("\"sid\":\"s\",", ""),
            good.Replace("\"src\":\"claude\",", ""), good.Replace("\"kind\":\"hook\",", ""), good.Replace("\"ts\":1768042800000", "\"ts\":-1"),
            good.Replace(",\"ts\":1768042800000", ""), good + new string(' ', 64 * 1024) })
            await pipe.ReceiveAsync(Bytes(bad), default);
        Assert.Equal(0, deliveries);
        Assert.Equal(9, pipe.Rejected);
        Assert.Equal(0, pipe.Accepted);
        Assert.NotNull(pipe.LastError);
        await pipe.ReceiveAsync(Bytes(good), default);
        Assert.Equal(10, pipe.Received);
        Assert.Equal(1, pipe.Accepted);
        Assert.Equal(1, deliveries);
        Assert.Null(pipe.LastError);
        Assert.NotNull(pipe.PreviousError);
        Assert.NotNull(pipe.LastSuccessAt);
    }

    [Fact]
    public void ExplicitEmptyPlanClearsPreviousProgress()
    {
        var s = new AgentSession { Kind = AgentKind.Claude, Id = "test" };
        ClaudeStateMachine.Apply(s, new EventMessage { Event = "PostToolUse", Plan = "set:cp" }, Start);
        Assert.Equal(50, s.ProgressPercent);
        var empty = ClaudeEventExtractor.FromHook("""{"session_id":"test","hook_event_name":"PostToolUse","tool_name":"TodoWrite","tool_input":{"todos":[]}}""");
        ClaudeStateMachine.Apply(s, empty!, Start);
        Assert.Null(s.PlanSteps);
        Assert.Null(s.ProgressPercent);
        Assert.False(s.ProgressIsPhaseEstimate);
    }

    [Fact]
    public void CodexPlanRequiresMatchingSuccessAndCannotUndoNewerPlan()
    {
        const string initial = """{"type":"event_msg","payload":{"type":"plan_update","plan":[{"step":"Build","status":"pending"}]}}""";
        const string call = """{"type":"response_item","payload":{"type":"function_call","call_id":"a","name":"update_plan","arguments":{"plan":[{"step":"Build","status":"completed"}]}}}""";
        const string failure = """{"type":"response_item","payload":{"type":"function_call_output","call_id":"a","output":"Error: rejected"}}""";
        const string success = """{"type":"response_item","payload":{"type":"function_call_output","call_id":"a","output":"Plan updated"}}""";
        Assert.Equal("pending", Assert.Single(ActivityDigest.Parse([initial, call]).Steps).Status);
        Assert.Equal("pending", Assert.Single(ActivityDigest.Parse([initial, call, failure, success]).Steps).Status);
        Assert.Equal("pending", Assert.Single(ActivityDigest.Parse([initial, call, initial, success]).Steps).Status);
        Assert.Equal("completed", Assert.Single(ActivityDigest.Parse([initial, call, success]).Steps).Status);
        Assert.Empty(ActivityDigest.Parse([call, """{"type":"event_msg","payload":{"type":"task_started"}}""", success]).Steps);
    }

    [Fact]
    public void WrappedCallIsConfirmedOnlyAfterSuccessfulResultAcrossIncrementalReads()
    {
        string path = Path.GetTempFileName();
        try
        {
            const string call = """{"type":"response_item","payload":{"type":"custom_tool_call","call_id":"wrapped","name":"exec","input":"text(await tools.update_plan({plan:[{step:\"Test\", status:\"completed\"}]}))"}}""";
            const string ok = """{"type":"response_item","payload":{"type":"custom_tool_call_output","call_id":"wrapped","output":"{}"}}""";
            const string failed = """{"type":"response_item","payload":{"type":"custom_tool_call_output","call_id":"wrapped","output":"{\"success\":false}"}}""";
            Assert.Empty(ActivityDigest.Parse([call, failed]).Steps);
            File.WriteAllText(path, call + "\n");
            Assert.Empty(ActivityDigest.Read(path).Steps);
            File.AppendAllText(path, ok + "\n");
            Assert.Equal("Test", Assert.Single(ActivityDigest.Read(path).Steps).Text);
            Assert.Equal("completed", Assert.Single(ActivityDigest.Read(path).Steps).Status);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ClaudePlanFailureOrUnrelatedResultCannotPublishCompletedSteps()
    {
        const string call = """{"type":"assistant","message":{"role":"assistant","content":[{"type":"tool_use","id":"a","name":"TodoWrite","input":{"todos":[{"content":"Build","status":"completed"}]}}]}}""";
        const string fail = """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"a","is_error":true,"content":"Private"}]}}""";
        const string ok = """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"a","content":"Private"}]}}""";
        Assert.Empty(ActivityDigest.Parse([call, fail]).Steps);
        Assert.Empty(ActivityDigest.Parse([call, ok.Replace("\"a\"", "\"b\"")]).Steps);
        var digest = ActivityDigest.Parse([call, ok]);
        Assert.Equal("completed", Assert.Single(digest.Steps).Status);
        Assert.Empty(digest.Updates);
    }
}

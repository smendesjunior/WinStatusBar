using WinStatusBar.Core.Ai;
using Xunit;

namespace WinStatusBar.Tests;

public class NativePlanTests
{
    [Fact]
    public void CodexPlanFollowsUpdatesAndResetsAtNextTurn()
    {
        string start = """{"type":"event_msg","payload":{"type":"task_started"}}""";
        string plan = """{"type":"response_item","payload":{"type":"function_call","name":"update_plan","channel":"analysis","arguments":{"plan":[{"step":"Build","status":"in_progress"}]}}}""";
        string next = """{"method":"turn/plan/updated","params":{"plan":[{"step":"Build","status":"completed"},{"step":"Test","status":"inProgress"}]}}""";
        string done = """{"type":"event_msg","payload":{"type":"plan_update","plan":[{"step":"Test","status":"completed"}]}}""";
        Assert.Equal("Build", Assert.Single(ActivityDigest.Parse([start, plan]).Steps).Text);
        var steps = ActivityDigest.Parse([start, plan, next]).Steps;
        Assert.Equal("in_progress", steps[1].Status);
        Assert.Equal(50, ActivityProgress.From(steps).Percent);
        Assert.Equal(100, ActivityProgress.From(ActivityDigest.Parse([plan, next, done]).Steps).Percent);
        Assert.Empty(ActivityDigest.Parse([plan, next, done, start]).Steps);
    }

    [Fact]
    public void WrappedCodexPlanAcceptsLiteralOnly()
    {
        string call = """{"type":"response_item","payload":{"type":"custom_tool_call","name":"exec","input":"text(await tools.update_plan({plan:[{step:\"Test\", status:\"completed\"}]}))"}}""";
        Assert.Equal("Test", Assert.Single(ActivityDigest.Parse([call]).Steps).Text);
        Assert.Empty(ActivityDigest.Parse([call.Replace("text(await", "// text(await")]).Steps);
        Assert.Empty(ActivityDigest.Parse([call.Replace("custom_tool_call\"", "custom_tool_call_output\"")]).Steps);
    }

    [Fact]
    public void ChecklistTracksNestedStepsAndSkipsExamples()
    {
        var steps = TaskChecklist.Parse("# Tasks\n- [x] Read\n  - [/] Edit\n* [ ] Test\n~~~\n- [x] Example\n~~~");
        Assert.Equal(new[] { "completed", "in_progress", "pending" }, steps.Select(s => s.Status));
        Assert.Null(TaskChecklist.AntigravityFile("../other"));
    }

    [Fact]
    public void OnlyCurrentRunMayPublishTasks()
    {
        var api = new ApiActivityProvider();
        string old = api.Begin("a", "antigravity", "Antigravity", null);
        string run = api.Begin("a", "antigravity", "Antigravity", null);
        api.ObserveResponse("a", old, "- [x] Old");
        api.AttachAntigravity("a", old, Guid.NewGuid().ToString());
        Assert.Null(api.Sessions.Single().TaskFile);
        Assert.Empty(api.Sessions.Single().ResponseSteps);
        string id = Guid.NewGuid().ToString();
        api.AttachAntigravity("a", run, id);
        Assert.EndsWith(Path.Combine(id, "task.md"), api.Sessions.Single().TaskFile);
        api.ObserveResponse("a", run, "- [/] Current");
        api.End("a", run, false, null);
        api.ObserveResponse("a", run, "- [x] Late");
        Assert.Equal("Current", Assert.Single(api.Sessions.Single().ResponseSteps).Text);
    }
}

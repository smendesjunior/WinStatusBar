using WinStatusBar.Core.Metrics;
using Xunit;

namespace WinStatusBar.Tests;

public class UpdatePanelTests
{
    [Fact] public void ARequestWithoutNativeMonitoringExpiresAndMayBeRetried()
    {
        var now = DateTimeOffset.UnixEpoch;
        var request = new WindowsUpdateRequest();
        Assert.True(request.TryStart(now, out var first));
        Assert.False(request.TryStart(now, out _));
        Assert.True(request.Observe(now.AddSeconds(89), null, false).Waiting);
        var elapsed = request.Observe(now.AddSeconds(90), null, false);
        Assert.False(elapsed.Waiting);
        Assert.NotNull(elapsed.Error);
        Assert.True(request.TryStart(now.AddMinutes(2), out _));
        request.Complete(first, "erro antigo");
        Assert.True(request.Observe(now.AddMinutes(2), null, false).Waiting);
    }

    [Fact] public void QuickScansBetweenTicksAndLateProgressClearRequestErrors()
    {
        var request = new WindowsUpdateRequest();
        var now = DateTimeOffset.UnixEpoch;
        var last = new DateTime(2026, 10, 1);
        request.Observe(now, last, false);
        request.TryStart(now, out _);
        Assert.True(request.Observe(now, last, false).Waiting);
        Assert.False(request.Observe(now, last.AddMinutes(1), false).Waiting);
        Assert.Null(request.Observe(now.AddMinutes(2), last.AddMinutes(1), false).Error);
        request.TryStart(now.AddMinutes(3), out _);
        Assert.NotNull(request.Observe(now.AddMinutes(5), null, false).Error);
        request.ObservedActivity();
        Assert.Null(request.Observe(now.AddMinutes(6), null, false).Error);
    }

    [Fact] public void ProgressLivesOnOnlyTheExactRevisionInThisSnapshot()
    {
        var current = new WindowsUpdateEntry("test", "Download") { UpdateId = "x", Revision = 1, Activity = new("Download", 90) };
        var next = new WindowsUpdateEntry("test", "Download") { UpdateId = "x", Revision = 2 };
        Assert.Equal(new WindowsUpdateIdentity("x", 2), WindowsUpdateIdentity.FromNative("x:2"));
        Assert.Equal(90, current.Activity!.Percent);
        Assert.Null(next.Activity);
        Assert.NotEqual(WindowsUpdatePresentation.Signature(current), WindowsUpdatePresentation.Signature(next));
        Assert.NotEqual(WindowsUpdatePresentation.Signature(current with { Activity = null }), WindowsUpdatePresentation.Signature(next));
    }

    [Fact] public void ActiveHoursAreAnIntervalAndNeverPromiseAReboot()
    {
        var night = WindowsUpdatePresentation.RestartDetail((22, 6));
        Assert.Contains("dia seguinte", night);
        Assert.Contains("não confirmado", night);
        Assert.NotEqual(night, WindowsUpdatePresentation.RestartDetail((8, 17)));
        Assert.Contains("novas", WindowsUpdatePresentation.GlobalRequestNotice);
    }

    [Fact] public async Task AStormOfEventsSharesOneBackgroundReadAndOneDeadline()
    {
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        var reader = new SnapshotReader<int>(() => { Interlocked.Increment(ref reads); return release.Task.GetAwaiter().GetResult(); });
        var requests = Enumerable.Range(0, 100).Select(_ => reader.ReadAsync()).ToArray();
        Assert.All(requests, task => Assert.Same(requests[0], task));
        await Assert.ThrowsAsync<TimeoutException>(() => requests[0].WaitAsync(TimeSpan.FromMilliseconds(10)));
        Assert.Same(requests[0], reader.ReadAsync());
        release.SetResult(4);
        Assert.All(await Task.WhenAll(requests), value => Assert.Equal(4, value));
        Assert.Equal(1, reads);
    }
}

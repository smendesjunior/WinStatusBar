using System.Diagnostics;
using WinStatusBar.Core.Integration;
using WinStatusBar.Services;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class RunningAppsSafetyTests
{
    private static readonly ProcessIdentity A = new(42, 101, @"C:\A\editor.exe", "owner", 1);
    private static readonly ProcessIdentity B = A with { Created = 202 };
    private static AppProcess Member(ProcessIdentity target, string title = "Document", long cpu = 100)
        => new(target.Pid, title, 1, target, cpu, true);

    private sealed class FakeHandle(ProcessIdentity identity) : IEndProcess
    {
        public ProcessIdentity Identity => identity;
        public int Calls { get; private set; }
        public bool Disposed { get; private set; }
        public bool Terminate() { Calls++; return true; }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void OnlyTheConfirmedInstanceCanBeEndedThroughTheVerifiedHandle()
    {
        foreach (var live in new[] { B, A with { Owner = "other" }, A with { Session = 2 },
            A with { ImagePath = @"C:\B\editor.exe" }, A with { Critical = true }, A })
        {
            var handle = new FakeHandle(live);
            int failed = RunningApps.ForceEnd([Member(A)], () => true, _ => handle);
            Assert.Equal(live == A ? 0 : 1, failed);
            Assert.Equal(live == A ? 1 : 0, handle.Calls);
            Assert.True(handle.Disposed);
        }
    }

    [Fact]
    public void NoEndWhenProtectedUnknownOrPermissionRevokedBeforeEffect()
    {
        foreach (var path in new[] { @"C:\Windows\explorer.exe", @"C:\Windows\svchost.exe", @"C:\Windows\ApplicationFrameHost.exe" })
        {
            var id = A with { ImagePath = path };
            var handle = new FakeHandle(id);
            Assert.Equal(1, RunningApps.ForceEnd([Member(id)], () => true, _ => handle));
            Assert.Equal(0, handle.Calls);
        }
        bool allowed = true;
        var current = new FakeHandle(A);
        Assert.Equal(1, RunningApps.ForceEnd([Member(A)], () => allowed, _ => { allowed = false; return current; }));
        Assert.Equal(1, RunningApps.ForceEnd([Member(A) with { Identity = null }], () => true, _ => current));
        Assert.Equal(0, current.Calls);
    }

    [Fact]
    public void CloseRequiresTheSameThreadProcessAndHostedAppAndLivePermission()
    {
        var frame = new RunningWindow(55, 8, A with { Pid = 99, ImagePath = @"C:\Windows\ApplicationFrameHost.exe" }, A);
        var direct = new RunningWindow(55, 8, A, A);
        var messages = new List<nint>();
        bool Send(nint hwnd) { messages.Add(hwnd); return true; }
        RunningApps.RequestClose([direct], () => true, _ => direct with { Owner = B, Target = B }, Send);
        RunningApps.RequestClose([direct], () => true, _ => direct with { Thread = 9 }, Send);
        RunningApps.RequestClose([frame], () => true, _ => frame with { Target = B }, Send);
        RunningApps.RequestClose([frame], () => true, _ => frame with { Owner = B }, Send);
        bool allowed = true;
        RunningApps.RequestClose([frame], () => allowed, _ => { allowed = false; return frame; }, Send);
        Assert.Empty(messages);
        RunningApps.RequestClose([frame], () => true, _ => frame, Send);
        RunningApps.RequestClose([direct], () => true, _ => direct, Send);
        Assert.Equal(new nint[] { 55, 55 }, messages);
    }

    [Fact]
    public void SearchKeepsDifferentOwnersSessionsAndExecutablesSeparateAndTitleMatchesLocal()
    {
        var candidates = new[]
        {
            Member(A, "Invoice"), Member(A with { Pid = 43 }), Member(A with { Pid = 44, Session = 2 }),
            Member(A with { Pid = 45, ImagePath = @"C:\B\editor.exe" }), Member(A with { Pid = 46, Owner = "other" })
        }.Select(p => ("editor", "Text editor", p));
        var match = Assert.Single(RunningApps.GroupSearch(candidates, "invoice"));
        Assert.Equal(A, Assert.Single(match.Processes).Identity);
        var names = RunningApps.GroupSearch(candidates, "editor");
        Assert.Equal(4, names.Count);
        Assert.Equal(2, names.Single(g => g.Processes.Any(p => p.Identity == A)).Processes.Count);
    }

    [Fact]
    public void RecycledParentsAndUnrelatedWorkersDoNotBelongToTheTree()
    {
        var child = A with { Pid = 43, Created = 102 };
        Assert.True(RunningApps.SameTreeMember(A, child));
        Assert.False(RunningApps.SameTreeMember(B, child));
        Assert.False(RunningApps.SameTreeMember(A, child with { Owner = "other" }));
        Assert.False(RunningApps.SameTreeMember(A, child with { Session = 2 }));
        Assert.False(RunningApps.SameTreeMember(A, child with { ImagePath = @"C:\B\editor.exe" }));
        Assert.False(RunningApps.SameTreeMember(A, child with { ImagePath = @"C:\A\worker.exe" }));
        Assert.False(RunningApps.SameTreeMember(null, child));
    }

    [Fact]
    public void ConfirmationSuspendsTenRefreshesAndInvalidatesInFlightResults()
    {
        var state = new AppListState();
        int started = state.Generation;
        object token = new();
        Assert.True(state.Begin(token));
        for (int i = 0; i < 10; i++)
        {
            Assert.True(state.IsCurrent(token));
            Assert.False(state.CanRender(state.Generation));
            Assert.False(state.Begin(new object()));
        }
        state.Invalidate();
        Assert.False(state.IsCurrent(token));
        Assert.False(state.CanRender(started));
        Assert.True(state.CanRender(state.Generation));
        Assert.True(state.Begin(new object()));
        Assert.False(state.IsCurrent(token));
    }

    [Fact]
    public void ANewConfirmationCannotAuthorizeAnOlderActionAlreadyInFlight()
    {
        var state = new AppListState();
        object previous = new(), next = new();
        Assert.True(state.Begin(previous));
        var handle = new FakeHandle(A);
        int opened = 0;
        int failed = RunningApps.ForceEnd([Member(A), Member(A with { Pid = 43 })], () => state.IsCurrent(previous), _ =>
        {
            opened++;
            state.Invalidate();
            Assert.True(state.Begin(next));
            return handle;
        });
        Assert.Equal(2, failed);
        Assert.Equal(1, opened);
        Assert.Equal(0, handle.Calls);
        Assert.True(state.IsCurrent(next));
    }

    [Fact]
    public void CpuBelongsToTheSameSnapshotAndPidCreationPair()
    {
        var tracker = new CpuTracker();
        long second = Stopwatch.Frequency;
        var before = Member(A, cpu: 0);
        var after = Member(A, cpu: TimeSpan.TicksPerSecond * Environment.ProcessorCount / 2);
        var other = Member(B, cpu: 2 * TimeSpan.TicksPerSecond);
        Assert.Null(tracker.Sample([before], second).For([before]));
        var original = tracker.Sample([after], 2 * second);
        var search = tracker.Sample([other], 3 * second);
        Assert.Null(search.For([other]));
        Assert.Null(original.For([other]));
        Assert.Equal(50, original.For([after, after]));
    }

    private static readonly InstalledApplication Installed = new("test", "App", "Vendor", "1",
        @"C:\A\remove.exe /u", null, null, true);

    [Fact]
    public async Task ReusedUninstallKeyCannotChangeTheConfirmedTarget()
    {
        int calls = 0;
        foreach (var changed in new[] { Installed with { Id = "new" }, Installed with { Name = "Different" }, Installed with { Publisher = "Other" },
            Installed with { Version = "2" }, Installed with { UninstallCommand = @"C:\B\remove.exe /u" },
            Installed with { PackageName = "new.package" }, Installed with { Removable = false }, null })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => InstalledApplications.UninstallConfirmedAsync(
                Installed, changed, _ => { calls++; return null; }, _ => { calls++; return Task.CompletedTask; }));
        }
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task NullStartIsNotSuccessAndMatchingPackageIsPassedToFake()
    {
        int calls = 0;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => InstalledApplications.UninstallConfirmedAsync(
            Installed, Installed, _ => { calls++; return null; }, _ => throw new Exception()));
        Assert.Equal(1, calls);
        Assert.Contains("confirmar", ex.Message);
        var package = Installed with { PackageName = "pkg", UninstallCommand = null };
        string? removed = null;
        await InstalledApplications.UninstallConfirmedAsync(package, package, _ => throw new Exception(),
            p => { removed = p; return Task.CompletedTask; });
        Assert.Equal("pkg", removed);
    }
}

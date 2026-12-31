using System.Diagnostics;
using WinStatusBar.Automation;
using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class DesktopWindowGuardTests
{
    private static readonly DesktopWindowGuard.Identity Original = new(123, 5, new(20, 20, 100, 200));

    [Fact]
    public void StaleMissingAndWrongObservationsNeverAuthorizeInput()
    {
        var now = DateTime.UtcNow;
        Assert.False(DesktopWindowGuard.ValidObservation(Original, null, now, now));
        Assert.False(DesktopWindowGuard.ValidObservation(Original, Original, now.AddMinutes(-2), now));
        Assert.False(DesktopWindowGuard.ValidObservation(Original, Original with { Window = 789 }, now, now));
        Assert.False(DesktopWindowGuard.ValidObservation(Original, Original with { Pid = 789 }, now, now));
        Assert.False(DesktopWindowGuard.ValidObservation(Original, Original with { Bounds = new(20, 20, 200, 200) }, now, now));
        Assert.True(DesktopWindowGuard.ValidObservation(Original, Original, now, now));
    }

    [Fact]
    public void CheckEveryInputStopsAtChangedFocusGeometryOrCancellation()
    {
        int effects = 0;
        var now = Original;
        void Send(CancellationToken ct = default)
        {
            DesktopWindowGuard.Check(Original, () => now, ct);
            effects++;
        }
        Send();
        now = Original with { Window = 2 };
        Assert.Throws<InvalidOperationException>(() => Send());
        now = Original with { Bounds = new(30, 10, 120, 200) };
        Assert.Throws<InvalidOperationException>(() => Send());
        now = Original;
        Assert.ThrowsAny<OperationCanceledException>(() => Send(new(true)));
        Assert.Equal(1, effects);
    }

    [Fact]
    public void OpeningIsNotProvedByAnUnrelatedFocusOrAnUnchangedWindow()
    {
        var app = new ProcessStartInfo("editor.exe");
        Assert.False(DesktopWindowGuard.ConfirmedOpen(app, 20, 40, "browser", "Unknown", true));
        Assert.False(DesktopWindowGuard.ConfirmedOpen(app, null, 40, "editor", "Editor", false));
        Assert.True(DesktopWindowGuard.ConfirmedOpen(app, 20, 20, "editor", "Editor", true));
        Assert.True(DesktopWindowGuard.ConfirmedOpen(app, null, 40, "editor", "Editor", true));
        var file = new ProcessStartInfo(@"C:\test\a.docx");
        Assert.False(DesktopWindowGuard.ConfirmedOpen(file, 20, 40, "WINWORD", "b.docx - Word", true));
        Assert.False(DesktopWindowGuard.ConfirmedOpen(file, 20, 20, "WINWORD", "ba.docx - Word", true));
        Assert.False(DesktopWindowGuard.ConfirmedOpen(new("https://example.test"), null, 40, "browser", "Home", true));
    }

    [Fact]
    public async Task BrokerStaDoesNotKeepTheProcessAliveAndSkipsCancelledWork()
    {
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        int effects = 0;
        var first = ActionSta.Run(() =>
        {
            started.SetResult(Thread.CurrentThread.IsBackground && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA);
            release.Wait(TimeSpan.FromSeconds(5));
            cancel.Token.ThrowIfCancellationRequested();
            return ++effects;
        }, cancel.Token);
        try
        {
            Assert.True(await started.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(cancel.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ActionSta.Run(() => ++effects, cancel.Token));
        }
        finally { release.Set(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(0, effects);
    }

    [Fact]
    public void SelectionIsReadOnlyFromTheConfirmedWindow()
    {
        var current = Original;
        string? Read() => DesktopWindowGuard.Selection(Original, () => current, () =>
        {
            current = Original with { Window = 999 };
            return "Texto de outra janela";
        }, default);
        Assert.Throws<InvalidOperationException>(() => Read());
        Assert.Null(DesktopWindowGuard.Selection(Original, () => Original, () => null, default));
        Assert.Equal("correto", DesktopWindowGuard.Selection(Original, () => Original, () => "correto", default));
    }

    [Fact]
    public void SessionDeletesOwnImagesAndExpiredOrphansOnly()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string Orphan(string name)
            {
                var path = Path.Combine(folder.FullName, name);
                File.WriteAllBytes(path, [1, 2, 3]);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));
                return path;
            }
            var old = Orphan($"observation-700-{Guid.NewGuid():N}.png");
            var legacy = Orphan("observation-701.png");
            var active = Orphan($"observation-702-{Guid.NewGuid():N}.png");
            var unrelated = Orphan("observation-mine.png");
            string own;
            using (var session = new DesktopCaptureFiles(folder.FullName, pid => pid == 702))
            {
                Assert.False(File.Exists(old));
                Assert.False(File.Exists(legacy));
                Assert.True(File.Exists(unrelated));
                Assert.True(File.Exists(active));
                own = session.Save(stream => stream.WriteByte(101));
                Assert.Throws<IOException>(() => session.Save(_ => throw new IOException()));
                Assert.Equal(3, Directory.GetFiles(folder.FullName).Length);
                Assert.Equal(new byte[]{101}, File.ReadAllBytes(own));
            }
            Assert.False(File.Exists(own));
            Assert.True(File.Exists(active));
            Assert.True(File.Exists(unrelated));
        }
        finally { folder.Delete(true); }
    }
}

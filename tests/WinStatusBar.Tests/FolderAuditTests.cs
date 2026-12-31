using System.ComponentModel;
using Windows.ApplicationModel.DataTransfer;
using WinStatusBar.Core.Integration;
using WinStatusBar.Core.Metrics;
using WinStatusBar.Services;
using Xunit;

namespace WinStatusBar.Tests;

public class FolderAuditTests
{
    private static RecentFolderItem Item(string name) => new(@"C:\Demo\" + name, name, false, DateTime.UnixEpoch);

    [Fact]
    public void LateLoadFailureAndHideNeverRestoreAnOldDestinationOrPrompt()
    {
        var session = new RecentFolderSession();
        var a = session.BeginLoad();
        var b = session.BeginLoad();
        var item = Item("abc");
        Assert.True(session.Publish(b, @"C:\Demo", [item]));
        Assert.False(session.Publish(a, @"C:\A", []));
        var listing = Assert.IsType<RecentFolderListing>(session.Current);
        Assert.Equal(@"C:\Demo", listing.Path);
        Assert.True(listing.Contains(item));
        Assert.False(listing.Contains(item with { }));
        bool cancelled = false;
        using var prompt = b.Register(() => cancelled = true);
        session.Invalidate(); // Hide sem Unloaded
        Assert.True(cancelled);
        Assert.False(listing.Contains(item));
        Assert.Null(session.Current);
        var next = session.BeginLoad();
        Assert.True(session.Publish(next, @"C:\Demo", [item with { }]));
        Assert.False(session.Current!.Contains(item));
        session.BeginLoad(); // a resolução falhou antes de Publish
        Assert.Null(session.Current);
        Assert.False(session.Publish(next, @"C:\Demo", [item]));
        session.Invalidate();
    }

    [Fact]
    public void DropRequiresShiftForMoveAndAllowsChoosingASourceInExplorer()
    {
        var move = DataPackageOperation.Move;
        var copy = DataPackageOperation.Copy;
        Assert.Equal(DataPackageOperation.None, RecentFolderSession.DropOperation(false, move));
        Assert.Equal(copy, RecentFolderSession.DropOperation(false, move | copy));
        Assert.Equal(move, RecentFolderSession.DropOperation(true, move | copy));
        Assert.Equal(copy, RecentFolderSession.DropOperation(true, copy));
        Assert.Equal(DataPackageOperation.None, RecentFolderSession.DropOperation(true, DataPackageOperation.Link));
        Assert.False(RecentFolderSession.CanDismiss(false, true, false));
        Assert.False(RecentFolderSession.CanDismiss(true, false, false));
        Assert.False(RecentFolderSession.CanDismiss(false, false, true));
        Assert.True(RecentFolderSession.CanDismiss(false, false, false));
    }

    [Fact]
    public void FiltersOnlyMaterializeTheCurrentPageEvenWhenTheQueriesAreDisjoint()
    {
        var session = new RecentFolderSession();
        var files = Enumerable.Range(0, 12000).Select(i => Item($"grupo-{i / 120:D3}-{i}")).ToArray();
        session.Publish(session.BeginLoad(), @"C:\Demo", files);
        var listing = session.Current!;
        Assert.Equal(12000, listing.Filter("").Matches);
        Assert.Equal(120, listing.Filter("").Items.Count);
        for (int g = 0; g < 100; g++)
        {
            string query = $"grupo-{g:D3}-";
            var page = listing.Filter(query);
            Assert.Equal(120, page.Items.Count);
            Assert.All(page.Items, entry => Assert.StartsWith(query, entry.Name));
        }
        session.Invalidate();
        Assert.Empty(listing.Filter("").Items);
    }

    [Fact]
    public async Task PartialCancellationReconcilesTwoOfFiveAndRejectsConflictingOperations()
    {
        using var started = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        string root = @"C:\Test-" + Guid.NewGuid();
        var original = new[] { Item("existing") };
        var actual = original.ToList();
        var op = FolderShellOperations.RunExclusiveAsync([root], () =>
        {
            actual.AddRange([Item("one"), Item("two")]);
            started.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return false; // o Shell interrompeu a cópia antes do terceiro item
        }, default);
        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
            var next = await FolderShellOperations.RunExclusiveAsync([root.ToUpperInvariant() + @"\"],
                () => throw new InvalidOperationException("operação concorrente"), default);
            Assert.False(next.Started);
            Assert.False(next.Completed);
        }
        finally { resume.Set(); }
        var partial = await op;
        Assert.True(partial.Started);
        Assert.False(partial.Completed);
        Assert.NotEmpty(partial.Message);
        Assert.Equal([Item("one").Path, Item("two").Path], RecentFolderListing.Changes(original, actual));
        var skipped = await FolderShellOperations.RunExclusiveAsync([root], () => true, new CancellationToken(true));
        Assert.False(skipped.Started);
        Assert.True((await FolderShellOperations.RunExclusiveAsync([root], () => true, default)).Completed);
    }

    [Fact]
    public async Task ErrorAfterStartingReleasesReservationAndKeepsReconciliationEnabled()
    {
        string root = @"C:\Test-" + Guid.NewGuid();
        var error = await FolderShellOperations.RunExclusiveAsync([root], () => throw new IOException("erro simulado"), default);
        Assert.True(error.Started);
        Assert.False(error.Completed);
        Assert.Equal("erro simulado", error.Message);
        Assert.True((await FolderShellOperations.RunExclusiveAsync([root], () => true, default)).Completed);
    }

    [Fact]
    public void RenameCannotActOnADifferentFileAtTheSamePath()
    {
        string root = Path.Combine(Path.GetTempPath(), "wsb-review-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "test.txt");
            File.WriteAllText(path, "original");
            var item = Assert.Single(RecentFolderItems.Read(root));
            Assert.True(RecentFolderItems.IsCurrent(item));
            File.WriteAllText(path, "replacement with a different length");
            File.SetLastWriteTimeUtc(path, item.Modified);
            Assert.False(RecentFolderItems.IsCurrent(item));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void IconCacheEvictsLeastRecentlyUsedAndRecoversAfterMissOrReplacement()
    {
        long now = 0;
        var cache = new IconCache<string>(64, 100, () => now);
        cache.Set("a", "a", 40);
        cache.Set("b", "b", 40);
        Assert.True(cache.TryGet("a", out _));
        cache.Set("c", "c", 40);
        Assert.False(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("a", out _));
        for (int i = 0; i < 5000; i++)
        {
            cache.Set($"path-{i}", "icon", i % 4);
            Assert.InRange(cache.Count, 0, 64);
            Assert.InRange(cache.Weight, 0, 100);
        }
        cache.Set("icon", null, 0, "v1");
        Assert.True(cache.TryGet("icon", out var missing, "v1"));
        Assert.Null(missing);
        now += 30_000;
        Assert.False(cache.TryGet("icon", out _, "v1"));
        cache.Set("icon", "old", 12, "v1");
        Assert.False(cache.TryGet("icon", out _, "v2"));
        cache.Set("icon", "new", 12, "v2");
        Assert.True(cache.TryGet("icon", out var updated, "v2"));
        Assert.Equal("new", updated);
        cache.Set("huge", "too big", 101);
        Assert.False(cache.TryGet("huge", out _));
        now += 300_001;
        Assert.False(cache.TryGet("icon", out _, "v2"));
        int generation = cache.Generation;
        cache.Clear();
        Assert.NotEqual(generation, cache.Generation);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.Weight);
    }

    [Fact]
    public void LaunchDistinguishesRequestedUnavailableAndRefusedAndReleasesTheHandle()
    {
        bool launched = false;
        var missing = ShellLaunch.Folder(@"C:\Absent", _ => false, _ => { launched = true; return null; });
        Assert.False(launched);
        Assert.Equal(ShellLaunchStatus.Unavailable, missing.Status);
        Assert.False(missing.Requested);
        var failed = ShellLaunch.Request("codex://threads/example0123", null, _ => throw new Win32Exception(5));
        Assert.Equal(ShellLaunchStatus.Error, failed.Status);
        Assert.False(failed.Requested);
        Assert.NotEmpty(failed.Message);
        var handle = new MemoryStream();
        var request = ShellLaunch.Request("example", null, psi => { Assert.True(psi.UseShellExecute); return handle; });
        Assert.Equal(ShellLaunchStatus.Requested, request.Status);
        Assert.False(handle.CanRead);
        Assert.True(ShellLaunch.Request("ms-settings:", null, _ => null).Requested);
    }
}

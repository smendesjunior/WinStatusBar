using WinStatusBar.Clip;
using WinStatusBar.Core.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class ClipHistoryRegressionTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("wsb-clip-history-");
    public void Dispose() => root.Delete(true);

    static ClipItem Add(Store store, string id, string text = "Texto")
    {
        var item = new ClipItem { Id = id, Kind = "text", Hash = id, Text = text, LastUsed = DateTime.Now };
        store.Save(item);
        store.Items.Add(item);
        return item;
    }

    [Theory]
    [InlineData("Administrador de clips de Windows")]
    [InlineData("Gestionnaire de clips Windows")]
    [InlineData("Windows クリップマネージャー")]
    [InlineData("Windows剪辑管理器")]
    [InlineData("ClipEterno")]
    public void ImportsLanguageFoldersWithBackupsAndPins(string oldName)
    {
        string legacy = root.CreateSubdirectory(oldName).FullName;
        string items = Directory.CreateDirectory(Path.Combine(legacy, "items")).FullName;
        string file = Path.Combine(legacy, "files", "old", "0", "a.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "cópia");
        File.WriteAllText(Path.Combine(items, "old.json"), System.Text.Json.JsonSerializer.Serialize(
            new { Id = "old", Kind = "files", Pinned = true, Files = new[] { "missing" }, Backups = new[] { file } }));
        File.WriteAllText(Path.Combine(legacy, "emojis.json"), "{}");
        using (var store = new Store(root.FullName))
        {
            Assert.Equal(Path.Combine(root.FullName, "Windows Clipmanager"), store.Dir);
            var item = Assert.Single(store.Items);
            Assert.True(item.Pinned);
            Assert.Equal("old", item.Id);
            Assert.True(File.Exists(Path.Combine(store.Dir, "emojis.json")));
            Assert.Equal("cópia", File.ReadAllText(Store.ResolveFile(item, 0)));
        }
        using var reopened = new Store(root.FullName);
        var again = Assert.Single(reopened.Items);
        Assert.Equal(Path.Combine(reopened.FilesDir, "old", "0", "a.txt"), Assert.Single(again.Backups));
    }

    [Fact]
    public void MergingAnotherLanguageNeverOverwritesConflictingRecords()
    {
        using (var first = new Store(root.FullName)) Add(first, "a", "correto");
        var legacy = root.CreateSubdirectory("Gestionnaire de clips Windows").CreateSubdirectory("items");
        File.WriteAllText(Path.Combine(legacy.FullName, "a.json"), """{"Id":"a","Kind":"text","Text":"outro"}""");
        File.WriteAllText(Path.Combine(legacy.FullName, "b.json"), """{"Id":"b","Kind":"text","Text":"legado"}""");
        using var store = new Store(root.FullName);
        Assert.Equal("correto", store.ReadFull(store.Items.Single(i => i.Id == "a")).Text);
        Assert.Equal("legado", store.ReadFull(store.Items.Single(i => i.Id == "b")).Text);
        Assert.Contains(root.EnumerateFiles("*.json", SearchOption.AllDirectories), f => File.ReadAllText(f.FullName).Contains("outro"));
    }

    [Fact]
    public void MasksTokenCrossingShortPreviewCutoffWithoutModifyingOriginal()
    {
        string text = new string(' ', 985) + "sk-proj-" + new string('x', 60);
        using var store = new Store(root.FullName);
        var item = Add(store, "token", text);
        Assert.DoesNotContain("sk-proj", store.Preview(item));
        Assert.Equal(text, store.ReadFull(item).Text);
    }

    [Theory]
    [InlineData("<a href='https://ex.org/nav'>Nav</a><!--StartFragment--><a href='https://ex.org/a'>Certo</a><!--EndFragment-->", "Certo")]
    [InlineData("<a href='https://ex.org/nav'>Nav</a><a href=https://ex.org/a>Certo</a>", "Certo")]
    [InlineData("<a data-href='https://ex.org/a' href='https://ex.org/nav'>Nav</a>", "a")]
    [InlineData("<a href='https://ex.org/a?other'>Outro</a>", "a")]
    public void LinkPreviewUsesOnlyTheMatchingDestination(string html, string expected)
        => Assert.Equal(expected, ClipLink.From("https://ex.org/a", html).Title);

    [Fact]
    public void MasksTokenCrossingExpandedPreviewCutoff()
    {
        string text = new string(' ', 99_990) + "ghp_" + new string('y', 40);
        Assert.DoesNotContain("ghp_", SecretMask.Preview(text, 100_000));
    }

    [Fact]
    public async Task OnlyUnchangedCardsFromTheConfirmedPlanAreCleared()
    {
        using var store = new Store(root.FullName);
        var old = Enumerable.Range(1, 5).Select(i => Add(store, "old" + i)).ToList();
        var plan = store.PlanClear();
        Assert.Equal(5, plan.Length);
        Add(store, "new1");
        Add(store, "new2");
        Assert.True(store.TryTogglePin(old[0]));
        old[1].LastUsed = old[1].LastUsed.AddMinutes(1);
        old[2].Name = "Nome alterado";
        store.Save(old[2]);
        var result = await store.ClearUnpinnedAsync(plan);
        Assert.Equal(2, result.Removed);
        Assert.Equal(0, result.Failed);
        Assert.Equal(new[] { "new1", "new2", "old1", "old2", "old3" }, store.Items.Select(i => i.Id).Order());
    }

    [Fact]
    public void PinFailureKeepsTheOriginalValue()
    {
        using var store = new Store(root.FullName);
        var card = Add(store, "card");
        using var locked = File.Open(Path.Combine(store.ItemsDir, "card.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.False(store.TryTogglePin(card));
        Assert.False(card.Pinned);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("png")]
    [InlineData("backup")]
    public async Task DeletionStaysPendingUntilAllFilesCanBeDeletedAndNeverReindexes(string lockedPart)
    {
        using var initial = new Store(root.FullName);
        var item = new ClipItem { Id = "card", Hash = "test", Kind = "image", ImageFile = "card.png", Text = "trecho" };
        initial.Save(item);
        initial.Items.Add(item);
        string json = Path.Combine(initial.ItemsDir, "card.json"), png = initial.ImagePath(item);
        string backup = Path.Combine(Directory.CreateDirectory(Path.Combine(initial.FilesDir, "card")).FullName, "test.txt");
        File.WriteAllText(png, "png");
        File.WriteAllText(backup, "backup");
        using (File.OpenRead(lockedPart == "json" ? json : lockedPart == "png" ? png : backup))
        {
            Assert.Equal(ClipDeletion.Pending, await initial.DeleteAsync(item));
            Assert.Empty(initial.Items);
            initial.Dispose();
            using var locked = new Store(root.FullName);
            Assert.Empty(locked.Items);
            using var db = new ClipDiskIndex(locked.IndexPath);
            Assert.Null(db.Preview("card"));
            Assert.Null(db.Text("card"));
            Assert.Empty(db.ReadHeaders());
        }
        using var reopened = new Store(root.FullName);
        Assert.Empty(reopened.Items);
        Assert.False(File.Exists(png) || File.Exists(backup) || File.Exists(json));
        Assert.Empty(Directory.GetFiles(reopened.ItemsDir));
    }

    [Fact]
    public async Task AReplacementOnDiskIsNeverDeletedByAStaleCard()
    {
        using var store = new Store(root.FullName);
        var card = Add(store, "same");
        string path = Path.Combine(store.ItemsDir, "same.json");
        File.WriteAllText(path, """{"Id":"same","Text":"novo"}""");
        Assert.Equal(ClipDeletion.Failed, await store.DeleteAsync(card));
        Assert.Contains("novo", File.ReadAllText(path));
        Assert.Contains(card, store.Items);
    }

    [Fact]
    public async Task LateBackupCannotLeaveFilesAfterSuccessfulDeletion()
    {
        using var store = new Store(root.FullName);
        var item = Add(store, "late");
        var write = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string folder = Path.Combine(store.FilesDir, item.Id);
        item.BackupJob = Task.Run(async () =>
        {
            await write.Task;
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "copy.txt"), "cópia");
        });
        var deleted = store.DeleteAsync(item);
        Assert.False(deleted.IsCompleted);
        write.SetResult();
        Assert.Equal(ClipDeletion.Removed, await deleted);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task WithoutIndexRemovalWaitsForARestartAndIsNotReportedAsComplete()
    {
        using var store = new Store(root.FullName, load: false);
        var item = Add(store, "offline");
        Assert.Equal(ClipDeletion.Pending, await store.DeleteAsync(item));
        Assert.NotEmpty(Directory.GetFiles(store.ItemsDir, "*.delete"));
        using var next = new Store(root.FullName);
        Assert.Empty(next.Items);
        Assert.Empty(Directory.GetFiles(next.ItemsDir));
    }

    [Fact]
    public void RecopyOfLegacyCardMatchesOnlyTheOriginalFormatting()
    {
        using var store = new Store(root.FullName);
        var old = new ClipItem { Id = "old", Kind = "text", Hash = "legacy", Text = "X", Html = "<b>X</b>" };
        store.Save(old);
        store.Items.Add(old);
        var copy = new ClipItem { Text = "X", Kind = "text", Hash = "new", Html = "<b>X</b>" };
        Assert.Same(old, store.FindDuplicate(copy, "legacy"));
        copy.Html = null;
        Assert.Null(store.FindDuplicate(copy, "legacy"));
        copy.Html = "<i>X</i>";
        Assert.Null(store.FindDuplicate(copy, "legacy"));
    }

    [Fact]
    public void OldCachedPreviewIsRemaskedAtTheOriginalBoundary()
    {
        using var store = new Store(root.FullName);
        string text = new string(' ', 985) + "sk-proj-" + new string('q', 45);
        var item = Add(store, "old", text);
        using (var db = new ClipDiskIndex(store.IndexPath))
        {
            var entry = db.ReadHeaders()["old"];
            db.Put("old", entry.Ticks, entry.Size, entry.Header, text[..1000], text);
        }
        Assert.DoesNotContain("sk-proj-", store.Preview(item));
    }
}

using WinStatusBar.Core.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class ClipDiskIndexTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("wsb-clip-index-");
    private ClipDiskIndex Open() => new(Path.Combine(_dir.FullName, "índice 📋.sqlite"));
    public void Dispose() => _dir.Delete(true);

    [Fact]
    public void ReopenReadsMetadataAndPayloadsIncludingEmbeddedNuls()
    {
        const long ticks = 638763048960123456L, size = 5000000000L;
        const string preview = "Prévia\0de 💬", text = "測試\0Ação\r\n🤝🏽\0fim";
        byte[] bytes = [1, 0, 42, 255];
        using (var db = Open())
        {
            db.Put("item", ticks, size, bytes, preview, text);
            db.Put("empty", 0, 0, [], "", "");
        }
        using var reopened = Open();
        var headers = reopened.ReadHeaders();
        Assert.Equal(2, headers.Count);
        Assert.Equal(ticks, headers["ITEM"].Ticks);
        Assert.Equal(size, headers["item"].Size);
        Assert.Equal(bytes, headers["item"].Header);
        Assert.Empty(headers["empty"].Header);
        Assert.Equal(preview, reopened.Preview("ITEM"));
        Assert.Equal(text, reopened.Text("item"));
        Assert.Equal("", reopened.Preview("empty"));
        Assert.Equal("", reopened.Text("empty"));
        Assert.Null(reopened.Text("missing"));
        Assert.Null(reopened.Preview("missing"));
    }

    [Fact]
    public void ReplaceAndDeleteUpdateEveryTable()
    {
        using (var db = Open())
        {
            db.Put("a", 1, 2, [3], "resumo", "antigo");
            db.Put("A", 4, 5, [6], "atual", "novo");
            var entry = Assert.Single(db.ReadHeaders()).Value;
            Assert.Equal(4, entry.Ticks);
            Assert.Equal(5, entry.Size);
            Assert.Equal(new byte[] { 6 }, entry.Header);
            Assert.Equal("atual", db.Preview("a"));
            Assert.Equal("novo", db.Text("A"));
            Assert.Empty(db.Search("antigo", default));
            db.Remove("a");
            db.Remove("a");
        }
        using var reopened = Open();
        Assert.Empty(reopened.ReadHeaders());
        Assert.Empty(reopened.Search("", default));
        Assert.Null(reopened.Text("a"));
        Assert.Null(reopened.Preview("a"));
    }

    [Fact]
    public void BatchRollsBackUpdatesInsertsAndDeletesAndRemainsUsable()
    {
        using var db = Open();
        db.WriteBatch(() =>
        {
            db.Put("a", 1, 1, [1], "a", "um");
            db.Put("b", 2, 2, [2], "b", "dois");
        });
        Assert.Throws<InvalidOperationException>(() => db.WriteBatch(() =>
        {
            db.Put("a", 3, 3, [3], "novo", "três");
            db.Remove("b");
            db.Put("c", 4, 4, [4], "c", "quatro");
            throw new InvalidOperationException();
        }));
        Assert.Equal(2, db.ReadHeaders().Count);
        Assert.Equal(1, db.ReadHeaders()["a"].Ticks);
        Assert.Equal("a", db.Preview("a"));
        Assert.Equal("um", db.Text("a"));
        Assert.Equal("dois", db.Text("b"));
        Assert.Null(db.Text("c"));
        db.Put("a", 5, 5, [5], "cinco", "cinco");
        Assert.Equal("cinco", db.Preview("a"));
    }

    [Fact]
    public void SearchUsesOrdinalIgnoreCaseAndNoPatternSyntax()
    {
        using var db = Open();
        var items = new Dictionary<string, string>
        {
            ["a"] = "Ação\0ÉRICA 🤝🏽 100%_certo",
            ["b"] = "Acao ação Erica _",
            ["c"] = "Sem conteúdo relevante",
            ["d"] = "alpha' OR 1=1; --",
            ["e"] = ""
        };
        foreach (var (id, text) in items) db.Put(id, 1, 2, [3], "prévia isolada", text);
        foreach (string term in new[] { "AÇÃO", "acao", "çã", "Érica", "\0é", "🤝🏽", "%_", "OR 1=1", "prévia", "", "ausente" })
        {
            var expected = items.Where(pair => pair.Value.Contains(term, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Key);
            Assert.True(db.Search(term, default).SetEquals(expected));
        }
    }

    [Fact]
    public void ReaderSeesCommittedSnapshotWhileAnotherThreadHoldsWriteBatch()
    {
        using var db = Open();
        db.Put("old", 1, 0, [], "", "antes");
        db.WriteBatch(() =>
        {
            db.Remove("old");
            db.Put("new", 2, 0, [], "", "depois");
            var result = Task.Run(() => db.Search("", default)).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Assert.Equal("old", Assert.Single(result));
        });
        Assert.Equal("new", Assert.Single(db.Search("", default)));
    }

    [Fact]
    public void CancelledSearchDoesNotBlockSubsequentReadsOrWrites()
    {
        using var db = Open();
        Assert.Throws<OperationCanceledException>(() => db.Search("teste", new CancellationToken(true)));
        db.Put("ok", 1, 1, [], "", "teste");
        Assert.Equal("ok", Assert.Single(db.Search("teste", default)));
    }

    [Fact]
    public void HeaderLoadAndNonMatchingSearchDoNotAllocateManagedStringsForBodies()
    {
        using var db = Open();
        var large = new string('a', 256 * 1024);
        db.WriteBatch(() =>
        {
            for (int i = 0; i < 16; i++) db.Put(i.ToString(), 1, large.Length, [1], large, large);
        });
        // Aquecer o interop e o JIT antes de medir as alocações da thread atual.
        db.ReadHeaders();
        db.Search("z", default);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var headers = db.ReadHeaders();
        var matches = db.Search("z", default);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(16, headers.Count);
        Assert.Empty(matches);
        Assert.True(bytes < 128 * 1024, $"Leitura alocou {bytes} bytes.");
    }
}

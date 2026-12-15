using WinStatusBar.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class ClipNamePersistenceTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("wsb-clip-names-");
    public void Dispose() => root.Delete(true);

    private static void AssertHeader(ClipItem item)
    {
        Assert.True(item.HeaderOnly);
        Assert.Null(item.Text);
        Assert.Null(item.Html);
        Assert.Null(item.Rtf);
    }

    [Theory]
    [InlineData("text", false)]
    [InlineData("link", true)]
    [InlineData("image", false)]
    [InlineData("files", true)]
    public void NamesSurviveRecopyWithoutChangingTheStoredContent(string kind, bool pinned)
    {
        string? text = kind == "image" ? null : "Conteúdo original";
        string? html = kind == "text" ? "<b>Conteúdo original</b>" : null;
        string? rtf = kind == "text" ? @"{\rtf1\ansi\b Conteudo original}" : null;
        var item = new ClipItem
        {
            Id = "card", Kind = kind, Pinned = pinned, Hash = "abc", Source = "Origem",
            Text = text, Html = html, Rtf = rtf,
            ImageFile = kind == "image" ? "card.png" : null,
            Files = kind == "files" ? ["projeto.pdf"] : null,
            Name = " Cópia do projeto ", AutoName = "Relatório mensal"
        };
        using (var store = new Store(root.FullName))
        {
            store.Save(item);
            AssertHeader(item);
            Assert.True(File.Exists(store.IndexPath));
        }

        // Ao copiar o mesmo conteúdo, o serviço reaproveita o cartão localizado pelo hash.
        using var reopened = new Store(root.FullName);
        Assert.Contains("0 lidos do disco", reopened.LoadReport);
        var duplicate = Assert.IsType<ClipItem>(reopened.FindHash("abc"));
        AssertHeader(duplicate);
        duplicate.Source = "Outro aplicativo";
        duplicate.LastUsed = DateTime.Now;
        reopened.Save(duplicate);
        var saved = Assert.Single(reopened.ReadItems());
        AssertHeader(saved);
        Assert.Equal("Cópia do projeto", saved.Name);
        Assert.Equal("Relatório mensal", saved.AutoName);
        Assert.Equal("Outro aplicativo", saved.Source);
        Assert.Equal(item.Pinned, saved.Pinned);
        Assert.Equal(item.Hash, saved.Hash);
        var full = reopened.ReadFull(saved);
        Assert.Equal(text, full.Text);
        Assert.Equal(html, full.Html);
        Assert.Equal(rtf, full.Rtf);
        AssertHeader(saved);
        Assert.Equal(item.ImageFile, saved.ImageFile);
        Assert.Equal(item.Files, saved.Files);

        saved.Name = " ";
        reopened.Save(saved);
        var cleared = Assert.Single(reopened.ReadItems());
        Assert.Empty(cleared.Name);
        Assert.Equal("Relatório mensal", cleared.AutoName);
        AssertHeader(cleared);
        Assert.Equal(text, reopened.ReadFull(cleared).Text);
    }

    [Fact]
    public void LegacyItemsAndIndexRemainReadableAfterRenaming()
    {
        const string old = """{"Id":"old","Kind":"text","Text":"Texto antigo"}""";
        using (var store = new Store(root.FullName, load: false))
        {
            File.WriteAllText(Path.Combine(store.ItemsDir, "old.json"), old);
            store.Adopt(store.ReadItems());
            var item = Assert.Single(store.Items);
            AssertHeader(item);
            Assert.Empty(item.Name);
            Assert.Empty(item.AutoName);
            item.Name = "Anotação";
            item.AutoName = "Rascunho";
            store.Save(item);
            Assert.True(File.Exists(store.IndexPath));
        }
        using var cached = new Store(root.FullName);
        Assert.Contains("0 lidos do disco", cached.LoadReport);
        var fromIndex = Assert.Single(cached.Items);
        AssertHeader(fromIndex);
        Assert.Equal("Anotação", fromIndex.Name);
        Assert.Equal("Rascunho", fromIndex.AutoName);

        fromIndex.Name = "Anotação final";
        cached.Save(fromIndex);
        var latest = Assert.Single(cached.ReadItems());
        AssertHeader(latest);
        Assert.Equal("Anotação final", latest.Name);
        Assert.Equal("Texto antigo", cached.ReadFull(latest).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndexRequiresBothOriginalTimestampAndOriginalSize(bool preserveTimestamp)
    {
        string path;
        using (var store = new Store(root.FullName, load: false))
        {
            path = Path.Combine(store.ItemsDir, "changed.json");
            File.WriteAllText(path, """{"Id":"changed","Kind":"text","Text":"antes"}""");
            store.Adopt(store.ReadItems());
            Assert.True(File.Exists(store.IndexPath));
        }
        var original = new FileInfo(path);
        long size = original.Length;
        var stamp = original.LastWriteTimeUtc;
        string next = preserveTimestamp ? "texto maior" : "agora";
        File.WriteAllText(path, $$"""{"Id":"changed","Kind":"text","Text":"{{next}}"}""");
        File.SetLastWriteTimeUtc(path, preserveTimestamp ? stamp : stamp.AddMinutes(-1));
        Assert.Equal(preserveTimestamp, File.GetLastWriteTimeUtc(path) == stamp);
        Assert.Equal(!preserveTimestamp, new FileInfo(path).Length == size);

        using var reopened = new Store(root.FullName);
        Assert.Contains("1 lidos do disco", reopened.LoadReport);
        var header = Assert.Single(reopened.Items);
        AssertHeader(header);
        Assert.Equal(next, reopened.Preview(header));
        Assert.Empty(reopened.Search("antes", reopened.Items, CancellationToken.None));
        Assert.Contains("changed", reopened.Search(next, reopened.Items, CancellationToken.None));
    }

    [Fact]
    public async Task FullTextBeyondPreviewIsSearchableUntilDeletion()
    {
        string prefix = new('a', 999);
        string text = prefix + "📎 Reunião anual";
        using (var initial = new Store(root.FullName))
            initial.Save(new ClipItem { Id = "long", Kind = "text", Text = text });
        using (var store = new Store(root.FullName))
        {
            var item = Assert.Single(store.Items);
            item.Name = "Agenda";
            store.Save(item);
            Assert.Equal(prefix, store.Preview(item));
            Assert.Contains("long", store.Search("REUNIÃO", store.Items, CancellationToken.None));
            Assert.Equal(text, store.ReadFull(item).Text);
            AssertHeader(item);
            var path = Path.Combine(store.ItemsDir, "long.json");
            store.Delete(item);
            Assert.Empty(store.Items);
            Assert.Empty(store.Search("anual", store.Items, CancellationToken.None));
            // A remoção do índice é síncrona e a do arquivo ocorre em segundo plano.
            for (int i = 0; i < 250 && File.Exists(path); i++) await Task.Delay(20);
            Assert.False(File.Exists(path));
        }
        using var reopened = new Store(root.FullName);
        Assert.Empty(reopened.Items);
    }

    [Fact]
    public void RenamingAStaleHeaderNeverOverwritesTheReplacement()
    {
        using var store = new Store(root.FullName);
        var item = new ClipItem { Id = "card", Kind = "text", Hash = "first", Text = "Antes" };
        store.Save(item);
        var path = Path.Combine(store.ItemsDir, "card.json");
        const string other = """{"Id":"card","Kind":"text","Hash":"second","Text":"Depois"}""";
        File.WriteAllText(path, other);
        item.Name = "Novo título";
        Assert.Throws<InvalidDataException>(() => store.Save(item));
        Assert.Equal(other, File.ReadAllText(path));
    }
}

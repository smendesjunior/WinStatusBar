using WinStatusBar.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class ClipNamePersistenceTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("wsb-clip-names-");
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData("text", false)]
    [InlineData("link", true)]
    [InlineData("image", false)]
    [InlineData("files", true)]
    public void NamesSurviveRecopyWithoutChangingTheStoredContent(string kind, bool pinned)
    {
        var store = new Store(root.FullName);
        var item = new ClipItem
        {
            Id = "card", Kind = kind, Pinned = pinned, Hash = "abc", Source = "Origem",
            Text = kind == "image" ? null : "Conteúdo original",
            ImageFile = kind == "image" ? "card.png" : null,
            Files = kind == "files" ? ["projeto.pdf"] : null,
            Name = " Cópia do projeto ", AutoName = "Relatório mensal"
        };
        store.Save(item);

        // Ao copiar o mesmo conteúdo, o serviço reaproveita o cartão localizado pelo hash.
        var reopened = new Store(root.FullName);
        var duplicate = Assert.IsType<ClipItem>(reopened.FindHash("abc"));
        duplicate.Source = "Outro aplicativo";
        duplicate.LastUsed = DateTime.Now;
        reopened.Save(duplicate);
        var saved = Assert.Single(reopened.ReadItems());
        Assert.Equal("Cópia do projeto", saved.Name);
        Assert.Equal("Relatório mensal", saved.AutoName);
        Assert.Equal("Outro aplicativo", saved.Source);
        Assert.Equal(item.Pinned, saved.Pinned);
        Assert.Equal(item.Hash, saved.Hash);
        Assert.Equal(item.Text, saved.Text);
        Assert.Equal(item.ImageFile, saved.ImageFile);
        Assert.Equal(item.Files, saved.Files);

        saved.Name = " ";
        reopened.Save(saved);
        var cleared = Assert.Single(reopened.ReadItems());
        Assert.Empty(cleared.Name);
        Assert.Equal("Relatório mensal", cleared.AutoName);
    }

    [Fact]
    public async Task LegacyItemsAndIndexRemainReadableAfterRenaming()
    {
        var store = new Store(root.FullName, load: false);
        const string old = """{"Id":"old","Kind":"text","Text":"Texto antigo"}""";
        string itemFile = Path.Combine(store.ItemsDir, "old.json");
        string index = Path.Combine(store.Dir, "indice.json");
        File.WriteAllText(itemFile, old);
        File.SetLastWriteTimeUtc(itemFile, DateTime.UtcNow.AddMinutes(-1));
        store.Adopt(store.ReadItems());
        var item = Assert.Single(store.Items);
        Assert.Empty(item.Name);
        Assert.Empty(item.AutoName);

        item.Name = "Anotação";
        item.AutoName = "Rascunho";
        store.Save(item);
        // Forçar o caminho de leitura rápida, fora da margem de segurança de dois segundos.
        File.SetLastWriteTimeUtc(itemFile, DateTime.UtcNow.AddMinutes(-1));
        store.WriteIndexIfStale();
        for (int i = 0; i < 250 && !File.Exists(index); i++) await Task.Delay(20);
        Assert.True(File.Exists(index));
        var cached = new Store(root.FullName);
        Assert.Contains("0 lidos do disco", cached.LoadReport);
        var fromIndex = Assert.Single(cached.Items);
        Assert.Equal("Anotação", fromIndex.Name);
        Assert.Equal("Rascunho", fromIndex.AutoName);

        fromIndex.Name = "Anotação final";
        cached.Save(fromIndex);
        var latest = Assert.Single(cached.ReadItems());
        Assert.Equal("Anotação final", latest.Name);
        Assert.Equal("Texto antigo", latest.Text);
    }
}

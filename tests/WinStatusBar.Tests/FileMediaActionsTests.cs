using System.IO.Compression;
using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class FileMediaActionsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("WinStatusBar-Actions-");
    private string At(params string[] parts) => Path.Combine([_folder.FullName, .. parts]);
    private string Write(string name, string content)
    {
        string path = At(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static QuickTarget Target(params string[] files) => new(0, 0, "explorer", "", files);
    private static Task<string> Run(string id, string[] files, string input = "", CancellationToken ct = default)
    {
        var target = Target(files);
        var action = FileMediaActions.List(target).Single(a => a.Id == "files." + id);
        Assert.Null(action.Disabled);
        Assert.False(action.UsesAI);
        return action.Run!(new(target, input, (_, _) => throw new InvalidOperationException("IA não esperada"), ct));
    }

    [Fact]
    public void RequiresSelectionAndDistinguishesTypes()
    {
        var all = FileMediaActions.List(Target()).ToArray();
        Assert.All(all, a => Assert.NotNull(a.Disabled));
        Assert.Equal(all.Length, all.Select(a => a.Id).Distinct().Count());
        var files = FileMediaActions.List(Target("documento.ZIP", "documento.txt")).ToDictionary(a => a.Id);
        Assert.NotNull(files["files.extract"].Disabled);
        Assert.NotNull(files["media.mp3"].Disabled);
        Assert.True(files["files.rename"].Required);
        Assert.NotNull(files["files.convert"].Agent);
        Assert.False(files["files.duplicates"].Writes);
    }

    [Fact]
    public async Task RoundTripKeepsEmptyFoldersAndNeverOverwrites()
    {
        var original = Write("Arquivos.zip", "já existia");
        var nested = Write(@"dados\sub\Ação.txt", "conteúdo");
        Directory.CreateDirectory(At("dados", "vazia"));
        var other = Write("outro.txt", "segundo");
        await Run("zip", [At("dados"), other]);
        Assert.Equal("já existia", File.ReadAllText(original));
        var zip = At("Arquivos (2).zip");
        await Run("extract", [zip]);
        await Run("extract", [zip]);
        Assert.True(Directory.Exists(At("Extraídos", "dados", "vazia")));
        Assert.Equal(File.ReadAllText(nested), File.ReadAllText(At("Extraídos", "dados", "sub", "Ação.txt")));
        Assert.Equal("segundo", File.ReadAllText(At("Extraídos (2)", "outro.txt")));
        Assert.Empty(_folder.EnumerateDirectories(".wsb-*"));
    }

    [Theory]
    [InlineData("../fora.txt")]
    [InlineData(@"a\..\..\fora.txt")]
    [InlineData("a.txt:conteudo")]
    [InlineData("/fora.txt")]
    [InlineData("CON.txt")]
    public async Task UnsafeArchiveRollsBack(string badName)
    {
        var path = At("inseguro.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntry("ok.txt");
            zip.CreateEntry(badName);
        }
        await Assert.ThrowsAnyAsync<IOException>(() => Run("extract", [path]));
        Assert.False(File.Exists(At("fora.txt")));
        Assert.Empty(_folder.GetDirectories());
    }

    [Fact]
    public async Task DuplicateNamesDoNotOverwriteWhenArchivingOrExtracting()
    {
        var a = Write(@"A\obra.txt", "primeiro");
        var b = Write(@"B\obra.txt", "segundo");
        await Run("zip", [a, b]);
        await Run("extract", [At("A", "Arquivos.zip")]);
        Assert.Equal("primeiro", File.ReadAllText(At("A", "Extraídos", "obra.txt")));
        Assert.Equal("segundo", File.ReadAllText(At("A", "Extraídos", "obra (2).txt")));
        var conflict = At("conflito.zip");
        using (var zip = ZipFile.Open(conflict, ZipArchiveMode.Create))
        {
            zip.CreateEntry("nome.txt");
            zip.CreateEntry("nome.txt");
        }
        await Assert.ThrowsAnyAsync<IOException>(() => Run("extract", [conflict]));
        Assert.False(Directory.Exists(At("Extraídos")));
    }

    [Fact]
    public async Task OrganizesCopiesAndKeepsAllSources()
    {
        string[] originals = [Write("Texto_1.TXT", "a"), Write("texto 1.txt", "b"), Write("semext", "c")];
        await Run("rename", originals, "Obra");
        await Run("normalize", originals);
        await Run("type", originals);
        await Run("date", originals);
        Assert.Equal("b", File.ReadAllText(At("Renomeados", "Obra 002.txt")));
        Assert.Equal("a", File.ReadAllText(At("Padronizados", "texto-1.txt")));
        Assert.Equal("b", File.ReadAllText(At("Padronizados", "texto-1 (2).txt")));
        Assert.True(File.Exists(At("Por tipo", "Sem extensão", "semext")));
        Assert.True(File.Exists(At("Por data", File.GetLastWriteTime(originals[0]).ToString("yyyy-MM"), "Texto_1.TXT")));
        Assert.All(originals, p => Assert.True(File.Exists(p)));
        await Assert.ThrowsAnyAsync<IOException>(() => Run("rename", originals, @"..\fora"));
    }

    [Fact]
    public async Task InventoryAndDuplicatesCompareContents()
    {
        string[] files = [Write("a", "igual"), Write("b", "igual"), Write("c", "falso")];
        var report = await Run("duplicates", files);
        Assert.Contains(files[0], report);
        Assert.Contains(files[1], report);
        Assert.DoesNotContain(files[2], report);
        await Run("list", files);
        Assert.Equal(files, File.ReadAllLines(At("Lista de arquivos.txt")));
    }

    [Fact]
    public async Task DuplicatesSkipAFileThatCannotBeRead()
    {
        // Um arquivo aberto por outro programa (ou apagado no meio da varredura) não derruba a comparação dos demais.
        string[] files = [Write("a", "igual"), Write("b", "igual"), Write("c", "preso")];
        string report;
        using (new FileStream(files[2], FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            report = await Run("duplicates", files);
        Assert.Contains(files[0], report);
        Assert.Contains(files[1], report);
        Assert.Contains("1 arquivo(s) não puderam ser lidos", report);
    }

    [Fact]
    public async Task CancelledOperationWritesNothing()
    {
        var source = Write("a.txt", "teste");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run("zip", [source], ct: new(true)));
        Assert.Single(_folder.GetFileSystemInfos());
    }

    public void Dispose() => _folder.Delete(recursive: true);
}

using System.Text.RegularExpressions;
using WinStatusBar.Core;
using Xunit;

namespace WinStatusBar.Tests;

/// <summary>Caches de tamanho fixo: ao encher, sai o item usado há mais tempo, nunca o que acabou de entrar.</summary>
public class RecentCacheTests
{
    [Fact]
    public void FullCacheDropsTheItemUsedLongestAgo()
    {
        var cache = new RecentCache<string, object>(3);
        object a = cache.GetOrAdd("a", () => new object());
        object b = cache.GetOrAdd("b", () => new object());
        object c = cache.GetOrAdd("c", () => new object());
        Assert.Same(a, cache.GetOrAdd("a", () => new object())); // "a" volta a ser usado: o mais antigo passa a ser "b"
        object d = cache.GetOrAdd("d", () => new object());      // sai "b"
        object e = cache.GetOrAdd("e", () => new object());      // sai "c", não o "d" que acabou de entrar
        Assert.Equal(3, cache.Count);
        Assert.Same(a, cache.GetOrAdd("a", () => new object()));
        Assert.Same(d, cache.GetOrAdd("d", () => new object()));
        Assert.Same(e, cache.GetOrAdd("e", () => new object()));
        Assert.NotSame(b, cache.GetOrAdd("b", () => new object()));
        Assert.False(cache.TryGet("c", out _));
    }

    [Fact]
    public void SetReplacesTheValueAndLookupsCountAsUse()
    {
        var cache = new RecentCache<string, string>(2, StringComparer.OrdinalIgnoreCase);
        cache.Set("Bloco de Notas", "a.exe");
        cache.Set("Paint", "b.exe");
        cache.Set("bloco de notas", "c.exe");                    // mesma chave: troca o valor, sem tirar ninguém
        Assert.Equal(2, cache.Count);
        cache.Set("PAINT", "b.exe");                             // regravar conta como uso: o menos recente é o Bloco de Notas
        Assert.True(cache.TryGet("Bloco de Notas", out var notes)); // consultar também conta: o menos recente volta a ser o Paint
        Assert.Equal("c.exe", notes);
        cache.Set("Word", "d.exe");                              // sai o Paint
        Assert.False(cache.TryGet("Paint", out _));
        Assert.True(cache.TryGet("bloco de notas", out _));
        Assert.True(cache.TryGet("Word", out var word));
        Assert.Equal("d.exe", word);
    }

    [Fact]
    public void NoCacheDropsTheFirstDictionaryKey()
    {
        // A primeira chave de um Dictionary não é a mais antiga: depois de uma remoção, a entrada nova ocupa o lugar vago
        // e passa a ser a primeira. Um cache que remove Keys.First() fica trocando só os itens recém-chegados.
        string src = Path.Combine(RepoSource.Root(), "src");
        var pattern = new Regex(@"\.Remove\(\s*\w+\.Keys\.First\(\)\s*\)");
        var found = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\bin\") && !f.Contains(@"\obj\"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: Path.GetRelativePath(src, f), Line: i + 1, Text: line)))
            .Where(l => pattern.IsMatch(l.Text))
            .Select(l => $"{l.File}:{l.Line}")
            .ToArray();
        Assert.Empty(found);
    }
}

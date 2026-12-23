using WinStatusBar.Core.Settings;
using Xunit;

namespace WinStatusBar.Tests;

public class SettingsSearchTests
{
    [Theory]
    [InlineData("  PERMISSÕES ", "permissoes")]
    [InlineData("Wi-Fi", "wifi")]
    [InlineData("Área   de transferência", "area de transferencia")]
    [InlineData("Chat  ›  Histórico", "chat historico")]
    [InlineData("搜索设置", "搜索设置")]
    public void NormalizesUserInputAndDisplayLabels(string input, string expected) =>
        Assert.Equal(expected, SettingsSearchTerm.Normalize(input));

    [Fact]
    public void RequiresAllWordsAndAcceptsThemAcrossFields()
    {
        var term = new SettingsSearchTerm("Chave de API", "IAs e contas › Claude Code", "anthropic");
        Assert.True(term.Score("api claude") > 0);
        Assert.True(term.Score("anthropic chave") > 0);
        Assert.Equal(0, term.Score("chave gemini"));
        Assert.Equal(0, term.Score(""));
    }

    [Fact]
    public void FavorsDirectMatchesOverSectionAndKeywordMatches()
    {
        var exact = new SettingsSearchTerm("Tema", "Cores");
        var prefix = new SettingsSearchTerm("Tema do Windows", "Cores");
        var indirect = new SettingsSearchTerm("Cor", "Tema");
        Assert.True(exact.Score("tema") > prefix.Score("tema"));
        Assert.True(prefix.Score("tema") > indirect.Score("tema"));
        Assert.True(indirect.Score("tema") > 0);
    }
}

using WinStatusBar.Core.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class ClipTextKindTests
{
    [Theory]
    [InlineData(null, false, "text")]
    [InlineData(null, true, "rich")]
    [InlineData("  \n\t", true, "rich")]
    [InlineData(" Texto de exemplo ", false, "text")]
    [InlineData(" Texto de exemplo ", true, "rich")]
    [InlineData("#a0E", false, "#AA00EE")]
    [InlineData(" #e13bCd\r\n", true, "#E13BCD")]
    [InlineData("#abcd", true, "rich")]
    [InlineData("#zzzzzz", false, "text")]
    [InlineData(" contato+teste@exemplo.org.br ", true, "email")]
    [InlineData("contato @exemplo.org", true, "rich")]
    [InlineData("contato@@exemplo.org", false, "text")]
    [InlineData("nome@exemplo.c", false, "text")]
    [InlineData(" +55 (11) 1111-2222 ", false, "number")]
    [InlineData("-R$ 1.234,56", true, "number")]
    [InlineData("٣٥%", true, "number")]
    [InlineData("R$ €", false, "text")]
    [InlineData("10+10", false, "text")]
    [InlineData("x={};", false, "text")]
    [InlineData("x={};\n", false, "text")]
    [InlineData("x={\n};", true, "code")]
    [InlineData("  CoNsT x\n1", true, "code")]
    [InlineData("SELECT\n1", false, "text")]
    [InlineData("1\n2", true, "number")]
    public void PreservesClassificationOrder(string? text, bool rich, string expected)
        => Assert.Equal(expected, ClipTextKind.Classify(text, rich));

    [Fact]
    public void UsesTrimmedLengthAndOriginalCodeThresholds()
    {
        Assert.Equal("number", ClipTextKind.Classify("   " + new string('1', 40), false));
        Assert.Equal("text", ClipTextKind.Classify(new string('1', 41), false));
        Assert.Equal("text", ClipTextKind.Classify("function".PadRight(29, 'x'), false));
        Assert.Equal("code", ClipTextKind.Classify("function".PadRight(30, 'x'), false));
        Assert.Equal("code", ClipTextKind.Classify("{}<>".PadRight(124, 'x'), false));
        Assert.Equal("rich", ClipTextKind.Classify("{}<>".PadRight(125, 'x'), true));
        Assert.Equal("code", ClipTextKind.Classify("{}<>;".PadRight(125, 'x'), true));
    }
}

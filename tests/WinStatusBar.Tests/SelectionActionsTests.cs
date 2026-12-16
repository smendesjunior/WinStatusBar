using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public class SelectionActionsTests
{
    private static readonly QuickTarget Empty = new(0, 0, "notepad", "Bloco de Notas", []);

    [Fact]
    public void EmptyForeignOrAmbiguousSelectionCannotBeEdited()
    {
        Assert.Same(Empty, SelectionActions.Capture(Empty));
        foreach (var t in new[] { Empty, Empty with { Text = "oi", Identity = "word:abc" },
            Empty with { Text = " ", Identity = "text:edit:abc" }, Empty with { Text = "texto\uFFFC", Identity = "text:edit:abc" } })
            Assert.All(SelectionActions.List(t), item => Assert.NotNull(item.Disabled));
    }

    [Theory]
    [InlineData("Olá mundo!", "mundo", 4)]
    [InlineData("valor", "valor", 0)]
    [InlineData("aaab", "aa", null)]
    [InlineData("dois dois", "dois", null)]
    [InlineData("seleção", "selecao", null)]
    [InlineData("oi", "", null)]
    public void ValuePatternOnlyReplacesAnUnambiguousExactMatch(string field, string selected, int? at)
        => Assert.Equal(at, SelectionActions.UniqueOffset(field, selected));

    [Fact]
    public void ReadOnlyProvidesResultsWithoutSendingOrEditing()
    {
        var t = Empty with { Text = "Olá", Identity = "text:read:x" };
        var actions = SelectionActions.List(t).ToArray();
        Assert.Equal(actions.Length, actions.Select(a => a.Id).Distinct().Count());
        Assert.All(actions, a =>
        {
            Assert.StartsWith("text.", a.Id);
            Assert.False(a.Writes);
            Assert.Null(a.Disabled);
            Assert.NotNull(a.Run);
        });
        var editable = SelectionActions.List(t with { Identity = "text:edit:x" }).ToDictionary(a => a.Id);
        Assert.False(editable["text.reply"].Writes);
        Assert.False(editable["text.plain"].Writes);
        Assert.True(editable["text.correct"].UsesAI);
        Assert.True(editable["text.correct"].Writes);
        Assert.False(editable["text.upper"].UsesAI);
    }

    [Fact]
    public async Task ChangedWindowStopsBeforeInvokingAi()
    {
        var t = Empty with { Text = "exemplo", Identity = "text:edit:x" };
        var run = new ActionRun(t, "", (_, _) => throw new Exception("A IA não deve ser chamada."), CancellationToken.None);
        var action = SelectionActions.List(t).Single(a => a.Id == "text.correct");
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.Run!(run));
    }

    [Theory]
    [InlineData("Texto solto")]
    [InlineData("{\"texto\":\"\"}")]
    [InlineData("{\"texto\":\"  \"}")]
    [InlineData("{\"texto\":\"um\",\"texto\":\"dois\"}")]
    [InlineData("{\"texto\":\"teste\",\"extra\":1}")]
    [InlineData("{\"texto\":123}")]
    [InlineData("{\"texto\":\"a\\u0000b\"}")]
    public void InvalidModelReplyNeverBecomesAReplacement(string raw)
        => Assert.Throws<InvalidOperationException>(() => SelectionActions.Parse(raw));

    [Theory]
    [InlineData("o cão ", "o gato", "o gato ")]
    [InlineData("  o cão\r\n", " o gato ", "  o gato\r\n")]
    [InlineData("cão", "\ngato\n", "gato")]
    public void KeepsBoundarySpacingWhenReplacingAWord(string selected, string result, string expected)
        => Assert.Equal(expected, SelectionActions.KeepSpacing(selected, result));

    [Fact]
    public void KeepsFormattingAndAccentsInModelResult()
        => Assert.Equal("  revisão\n2", SelectionActions.Parse("```json\n{\"texto\":\"  revisão\\n2\"}\n```"));
}

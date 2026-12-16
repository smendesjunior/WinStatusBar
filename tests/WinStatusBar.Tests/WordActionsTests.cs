using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public class WordActionsTests
{
    private static readonly QuickTarget Word = new(1, 2, "winword", "Documento - Word", [], Identity: "doc");

    [Fact]
    public void RequiresWordAndSelectionForDirectTextEdits()
    {
        Assert.All(WordActions.List(Word with { App = "explorer" }), a => Assert.NotNull(a.Disabled));
        Assert.All(WordActions.List(Word with { Identity = "" }), a => Assert.NotNull(a.Disabled));
        var empty = WordActions.List(Word).ToDictionary(a => a.Id);
        Assert.NotNull(empty["word.correct"].Disabled);
        Assert.Null(empty["word.document"].Disabled);
        var active = WordActions.List(Word with { Text = "texto" }).ToDictionary(a => a.Id);
        Assert.All(active.Values, a =>
        {
            Assert.NotNull(a.Run);
            Assert.Null(a.Disabled);
            Assert.True(a.Writes);
        });
        Assert.True(active["word.correct"].UsesAI);
        Assert.False(active["word.upper"].UsesAI);
        Assert.False(active["word.pdf"].UsesAI);
    }

    [Fact]
    public async Task DoesNotSendStaleTextToModel()
    {
        var target = Word with { Window = 0, Text = "texto" };
        var action = WordActions.List(target).Single(a => a.Id == "word.correct");
        var run = new ActionRun(target, "", (_, _) => throw new Exception("IA chamada indevidamente"), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.Run!(run));
    }

    [Fact]
    public void RewritesKeepWordParagraphMarkersAndSpacing()
    {
        Assert.Equal("  Olá\rMundo. \r", WordActions.ReadSelection("{\"text\":\"Olá\\nMundo.\"}", "  Texto. \r"));
        Assert.Equal("Bom dia!", WordActions.ReadSelection("```json\n{\"text\":\"Bom dia!\"}\n```", "Bom dia"));
    }

    [Theory]
    [InlineData("Corrigi seu documento.")]
    [InlineData("null")]
    [InlineData("{\"text\":null}")]
    [InlineData("{\"text\":\"  \"}")]
    [InlineData("{\"text\":\"campo\\u0007\"}")]
    public void RejectsEmptyTextAndWordControlCharacters(string response) =>
        Assert.Throws<InvalidOperationException>(() => WordActions.ReadSelection(response, "texto"));

    [Theory]
    [InlineData("[null]")]
    [InlineData("[{\"id\":2,\"text\":\"Novo\"}]")]
    [InlineData("[{\"id\":1,\"text\":\"Aaa\"},{\"id\":1,\"text\":\"Bbb\"}]")]
    [InlineData("[{\"id\":1,\"text\":\"Título\\nTexto\"}]")]
    [InlineData("[{\"id\":1,\"text\":\"\"}]")]
    public void RejectsUnexpectedOrAmbiguousParagraphEdits(string response) =>
        Assert.Throws<InvalidOperationException>(() => WordActions.ReadCorrections(response, [new(1, "Texto")]).ToList());

    [Theory]
    [InlineData("Mede 1,52 e -2,30 m.")]
    [InlineData("Mede 1,25 e 2,30 m.")]
    [InlineData("Mede -2,30 e 1,25 m.")]
    [InlineData("Mede 1,25 m.")]
    public void ProofreadingRejectsNumericChanges(string answer)
    {
        const string old = "Mede 1,25 e -2,30 m.";
        string json = System.Text.Json.JsonSerializer.Serialize(new { id = 1, text = answer });
        Assert.Throws<InvalidOperationException>(() => WordActions.ReadSelection(json, old));
        Assert.Throws<InvalidOperationException>(() => WordActions.ReadCorrections("[" + json + "]", [new(1, old)]).ToArray());
    }

    [Fact]
    public void ReturnsOnlyChangedParagraphs()
    {
        var edits = WordActions.ReadCorrections("[{\"id\":1,\"text\":\"Olá\"},{\"id\":3,\"text\":\"Bom dia\"}]",
            [new(1, "Olá"), new(2, "Mundo"), new(3, "\tBom diia")]);
        Assert.Equal(new WordActions.Paragraph(3, "\tBom dia"), Assert.Single(edits));
    }
}

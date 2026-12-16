using System.Text.Json;
using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class WebMailActionsTests
{
    private static QuickTarget Window(string app, string title = "Documento", string text = "")
        => new(42, 17, app, title, [], text);

    [Theory]
    [InlineData("chrome", "(3) WhatsApp - Google Chrome", 8, 7)]
    [InlineData("msedge", "Caixa de Entrada – Outlook – Microsoft Edge", 8, 7)]
    [InlineData("firefox", "Projeto - Gmail — Mozilla Firefox", 8, 7)]
    [InlineData("brave", "Como usar o WhatsApp no PC - Brave", 0, 7)]
    [InlineData("notepad", "Gmail - Bloco de Notas", 0, 0)]
    [InlineData("whatsapp.root", "WhatsApp", 8, 0)]
    [InlineData("outlook", "Assunto", 8, 0)]
    [InlineData("olk", "Email", 8, 0)]
    public void OffersRelevantActionsOnly(string app, string title, int mail, int web)
    {
        var items = WebMailActions.List(Window(app, title)).ToList();
        Assert.Equal(16, items.DistinctBy(x => x.Id).Count());
        Assert.Equal(mail, items.Count(x => x.Group == "Mensagens" && x.Disabled is null));
        Assert.Equal(web, items.Count(x => x.Group == "Navegador" && x.Disabled is null));
        Assert.All(items, x =>
        {
            Assert.True(x.UsesAI);
            Assert.NotEqual(x.Run is null, x.Agent is null);
        });
    }

    [Fact]
    public void MissingWindowDisablesBothGroups()
    {
        var missing = Window("chrome", "Gmail", "texto") with { Window = 0 };
        Assert.All(WebMailActions.List(missing), a => Assert.NotNull(a.Disabled));
    }

    [Theory]
    [InlineData("mail.summary")]
    [InlineData("mail.translate")]
    [InlineData("mail.tasks")]
    [InlineData("web.table")]
    [InlineData("web.explain")]
    public async Task ReadSelectedTextUsesNoDesktopToolsAndQuotesInput(string id)
    {
        var t = Window("msedge", "Gmail", "A\n\"ordem\" de teste");
        var action = WebMailActions.List(t).Single(x => x.Id == id);
        Assert.Null(action.Agent);
        Assert.Null(action.Disabled);
        Assert.False(action.Writes);
        string result = await action.Run!(new(t, "Preferência", (prompt, _) =>
        {
            Assert.Contains("Preferência", prompt);
            Assert.Equal(t.Text, JsonSerializer.Deserialize<string>(prompt.Split('\n')[^1]));
            return Task.FromResult("ok");
        }, default));
        Assert.Equal("ok", result);
    }

    [Fact]
    public async Task SummarizingReadsOnlyThePageOnDemandAndHonorsCancellation()
    {
        var t = Window("chrome", text: "Trecho");
        var reads = 0;
        var action = WebMailActions.List(t, () => { reads++; return "Texto completo"; }).Single(x => x.Id == "web.summary");
        Assert.Equal(0, reads);
        Assert.False(action.Writes);
        var run = new ActionRun(t, "", (prompt, _) => Task.FromResult(prompt), default);
        string prompt = await action.Run!(run);
        Assert.Equal(1, reads);
        Assert.Contains("Texto completo", prompt);
        Assert.DoesNotContain(t.Text, prompt);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => action.Run(run with { Token = new CancellationToken(true) }));
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task UnreadablePageDoesNotFallBackToOtherData()
    {
        var t = Window("chrome", text: "Trecho");
        var action = WebMailActions.List(t, () => null).Single(x => x.Id == "web.summary");
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.Run!(new(t, "", (_, _) => throw new Exception(), default)));
    }

    [Fact]
    public void FormsRequireInputAndMessagingEditsAreDraftOnly()
    {
        var actions = WebMailActions.List(Window("chrome", "WhatsApp Web")).ToDictionary(x => x.Id);
        Assert.True(actions["web.fill"].Required);
        Assert.All(actions.Values.Where(x => x.Agent != null), x => Assert.Contains("Não envie", x.Agent));
        Assert.Contains("rascunho", actions["mail.reply"].Agent);
        Assert.Contains("sem salvar", actions["mail.event"].Agent);
    }
}

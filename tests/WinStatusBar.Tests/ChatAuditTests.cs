using System.Text.Json;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Codex;
using WinStatusBar.Core.QuickActions;
using WinStatusBar.Core.Settings;
using Xunit;
using T = WinStatusBar.Core.Ai.AgentPrompt.Target;

namespace WinStatusBar.Tests;

public class ChatAuditTests
{
    private static string View(string file) => RepoSource.Read("src", "WinStatusBar", "Views", file);
    private static AgentPrompt.Catalog Model(string id) => new([new(id, id, [], null)], id, null, null);

    [Theory]
    [InlineData("histórico")]
    [InlineData("destino")]
    [InlineData("fechamento")]
    [InlineData("nova vazia")]
    [InlineData("parar")]
    [InlineData("nenhum")]
    public async Task PreparingTurnUsesOnlyItsDraftAndNeverSendsToAnotherConversation(string change)
    {
        object? conversation = change == "nova vazia" ? null : new();
        string destination = "auto";
        var files = new List<string> { "anexo A" };
        var draft = new ChatTurn("pergunta A", destination, conversation, files, web: false, allowEdits: true, context: true, fromComposer: true);
        object? ticket = draft;
        using var stop = new CancellationTokenSource();
        bool closing = false;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        async Task Send()
        {
            await ready.Task;
            if (!draft.IsCurrent(ticket, conversation, destination, closing, stop.Token)) return;
            calls.Add(draft.Prompt + " " + Assert.Single(draft.Files));
            Assert.False(draft.Web);
            Assert.True(draft.AllowEdits);
        }
        var pending = Send();
        files.Clear();
        files.Add("anexo B");
        switch (change)
        {
            case "histórico": conversation = new(); break;
            case "destino": destination = "api"; break;
            case "fechamento": closing = true; break;
            case "nova vazia": ticket = null; break;
            case "parar": stop.Cancel(); break;
        }
        ready.SetResult();
        await pending;
        Assert.Equal(change == "nenhum" ? new[] { "pergunta A anexo A" } : [], calls);
        Assert.Equal("anexo B", Assert.Single(files));
    }

    [Fact]
    public void ComposerIsReservedBeforeWaitingAndNotClearedAgain()
    {
        string body = ApiResumeSourceTests.Body(View("BarWindow.Command.cs"), "private async Task SubmitCommandAsync(ChatTurn ticket");
        int wait = body.IndexOf("await ", StringComparison.Ordinal);
        Assert.True(wait > 0);
        Assert.Contains("_panelInput.Text = string.Empty", body[..wait]);
        Assert.DoesNotContain("_panelInput.Text = string.Empty", body[wait..]);
        Assert.DoesNotContain("_attachments.ToList()", body[wait..]);
        Assert.Contains("ChooseDestinationAsync(ticket.Prompt", body);
        Assert.True(body.IndexOf("await CatalogFor(", StringComparison.Ordinal) < body.IndexOf("_conv = new Conversation", StringComparison.Ordinal));
        Assert.Contains("if (!Current()) return;", body);
    }

    [Fact]
    public async Task RevokingEditsInterruptsPendingNativeWriteEvenWhenReenabled()
    {
        using var edit = new ChatEditPermission { Enabled = true };
        using var old = edit.StartCommand(writes: true);
        using var read = edit.StartCommand(writes: false);
        var ai = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string document = "inicial";
        async Task Apply(CancellationToken token)
        {
            string replacement = await ai.Task;
            await ActionSta.Run(() => document = replacement, token);
        }
        var pending = Apply(old.Token);
        edit.Enabled = false;
        edit.Enabled = true;
        ai.SetResult("novo");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal("inicial", document);
        Assert.False(read.IsCancellationRequested);
        using var next = edit.StartCommand(writes: true);
        await Apply(next.Token);
        Assert.Equal("novo", document);
    }

    [Fact]
    public async Task OldCatalogCannotPublishAfterNewCredentialAndJoiningDoesNotStartASecondProbe()
    {
        var loader = new ChatCatalogLoader();
        var late = new TaskCompletionSource<AgentPrompt.Catalog>(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = new TaskCompletionSource<AgentPrompt.Catalog>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken probe = default;
        var a = loader.GetAsync("A", token => { probe = token; return late.Task; }, default);
        var b = loader.GetAsync("B", _ => current.Task, default);
        var b2 = loader.GetAsync("B", _ => throw new InvalidOperationException(), default);
        current.SetResult(Model("B"));
        Assert.Equal("B", (await b).AppModel);
        Assert.Equal("B", (await b2).AppModel);
        late.SetResult(Model("A"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
        Assert.True(probe.IsCancellationRequested);
    }

    [Fact]
    public async Task LastWaiterLeavingCancelsAStalledCatalog()
    {
        using var timeout = new CancellationTokenSource();
        var loader = new ChatCatalogLoader();
        var late = new TaskCompletionSource<AgentPrompt.Catalog>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken probe = default;
        var pending = loader.GetAsync("A", token => { probe = token; return late.Task; }, timeout.Token);
        timeout.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(probe.IsCancellationRequested);
        late.SetResult(Model("antigo"));
        Assert.Equal("novo", (await loader.GetAsync("A", _ => Task.FromResult(Model("novo")), default)).AppModel);
    }

    [Fact]
    public void AutoRoutingExcludesConfirmedBlocksFromAuxiliaryFinalAndFallback()
    {
        var now = DateTimeOffset.UtcNow;
        var quota = new QuotaSnapshot { Primary = new(AgentKind.Codex, "5h", 100, now.AddMinutes(1), 300, now, "teste") };
        var all = new Dictionary<T, AgentPrompt.Catalog> { [T.Codex] = Model("mini"), [T.Local] = Model("local") };
        var available = AutoDestinationRouter.Executable(all, t => t == T.Codex && quota.IsBlocked(now));
        Assert.Empty(AutoDestinationRouter.Routers(available));
        Assert.Equal(T.Local, AutoDestinationRouter.LastResort(available));
        Assert.Null(AutoDestinationRouter.Parse("""{"target":"codex","model":"mini","effort":null,"reason":"rápido"}""", available));
        Assert.Single(AutoDestinationRouter.Routers(AutoDestinationRouter.Executable(all, _ => quota.IsBlocked(now.AddMinutes(2)))));
        all.Remove(T.Local);
        Assert.Empty(AutoDestinationRouter.Executable(all, _ => true));
        Assert.Single(AutoDestinationRouter.Executable(all, _ => false));
    }

    [Fact]
    public void SavingTenTurnsDoesNotAuthorizeAIAndOptInIsBoundToTheOriginalAccountAndBudget()
    {
        var settings = new AppSettings { CommandSaveHistory = true, ApiCredentialResource = "A" };
        var identity = ChatProfile.Capture(settings, 1);
        int calls = 0;
        for (int turn = 0; turn < 10; turn++)
        {
            calls++;
            if (ChatSummary.CanRequest(settings, identity, 1, 0)) calls++;
        }
        Assert.Equal(10, calls);
        settings.CommandAiHistorySummary = true;
        Assert.True(ChatSummary.CanRequest(settings, identity, 1, 0));
        Assert.False(ChatSummary.CanRequest(settings, identity, 1, ChatSummary.MaxCalls));
        Assert.False(ChatSummary.CanRequest(settings, identity, 2, 0));
        settings.ApiCredentialResource = "B";
        Assert.False(ChatSummary.CanRequest(settings, identity, 1, 0));
        Assert.True(ChatSummary.Options(T.Api).TitleOnly);
        Assert.True(ChatSummary.Options(T.Api).Ephemeral);
    }

    [Fact]
    public async Task ADiscardedPasteLeavesNeitherAChipNorAPngAndPreservesPreviousFiles()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var chips = new List<string>();
        try
        {
            await ChatPaste.PublishAsync(new MemoryStream([1, 2]), directory, () => true, chips.Add);
            string good = Assert.Single(chips);
            int checks = 0;
            await ChatPaste.PublishAsync(new MemoryStream([3, 4]), directory, () => ++checks == 1, chips.Add);
            Assert.Equal(good, Assert.Single(chips));
            Assert.Equal(good, Assert.Single(Directory.GetFiles(directory)));
            Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(good));
            Assert.Throws<InvalidDataException>(() => ChatPaste.CheckSize(20, uint.MaxValue, 100));
            Assert.Throws<InvalidDataException>(() => ChatPaste.CheckSize(ulong.MaxValue, 1, 1));
        }
        finally
        {
            foreach (var chip in chips) File.Delete(chip);
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    [Fact]
    public void PluginChoiceRechecksTheCurrentMentionAndReplacesItsWholeName()
    {
        const string text = "@g anterior @giant";
        var plugin = new CodexPluginMention("id", "github", "GitHub", null);
        var first = CodexComposerProtocol.InsertMention(text, 2, plugin);
        var last = CodexComposerProtocol.InsertMention(text, text.IndexOf("@gi", StringComparison.Ordinal) + 3, plugin);
        Assert.Equal("@github anterior @giant", first?.Text);
        Assert.Equal("@g anterior @github ", last?.Text);
        Assert.Null(CodexComposerProtocol.InsertMention("x", 99, plugin));
        Assert.Null(CodexComposerProtocol.InsertMention("@zoom", 5, plugin));
    }

    [Theory]
    [InlineData("""{"mode":"form","requestedSchema":{"type":"object","properties":{},"required":[]}}""", true)]
    [InlineData("""{"requestedSchema":{"type":"object","properties":{}}}""", true)]
    [InlineData("""{"requestedSchema":{"type":"object","properties":{"login":{"type":"string"}}}}""", false)]
    [InlineData("""{"mode":"url","requestedSchema":{"type":"object","properties":{}}}""", false)]
    [InlineData("""{"url":"https://example.invalid","requestedSchema":{"type":"object","properties":{}}}""", false)]
    [InlineData("""{"requestedSchema":{"type":"object","properties":{},"oneOf":[]}}""", false)]
    [InlineData("""{"requestedSchema":{"type":"object","properties":{},"required":["x"]}}""", false)]
    [InlineData("""{"schema":{"properties":{}}}""", false)]
    [InlineData("""{}""", false)]
    [InlineData("""null""", false)]
    public void OnlyKnownEmptyElicitationIsASimpleConfirmation(string json, bool expected)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(expected, CodexComposerProtocol.IsSimpleConfirmation(doc.RootElement));
    }
}

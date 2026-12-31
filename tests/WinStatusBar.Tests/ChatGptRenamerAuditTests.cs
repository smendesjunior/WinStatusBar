using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinStatusBar.Core.Ai.Codex;
using Xunit;

namespace WinStatusBar.Tests;

[Collection(nameof(PresenceCollection))]
public sealed class ChatGptRenamerAuditTests : IDisposable
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(send(request));
    }

    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    private bool _enabled = true, _blocked, _fail, _changeChat, _changeCodex;
    private int _chatCount = 1, _codexCount, _inferences, _listReads, _patches, _sets;
    private string _model = "synthetic", _chatTitle = "Novo chat", _codexTitle = "Conversa";
    private bool _allFormatted;
    private string? _precondition;
    private Action? _duringGeneration;
    private readonly HttpClient _client;
    private readonly ChatGptTitleRenamer _renamer;

    public ChatGptRenamerAuditTests()
    {
        _client = new HttpClient(new Handler(Respond));
        _renamer = new ChatGptTitleRenamer(() => _enabled, () => _blocked, _ => { })
        {
            UtcNow = () => _now, Spacing = TimeSpan.Zero, Client = _client,
            Credentials = () => new("synthetic", "account", _model), Rpc = Rpc
        };
    }

    private static HttpResponseMessage Json(object data) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(data)) };

    private HttpResponseMessage Respond(HttpRequestMessage req)
    {
        var uri = req.RequestUri!;
        if (uri.AbsolutePath.EndsWith("/conversations"))
        {
            _listReads++;
            int offset = int.Parse(uri.Query.Split("offset=")[1].Split('&')[0]);
            int count = Math.Min(100, Math.Max(0, _chatCount - offset));
            return Json(new { items = Enumerable.Range(offset, count).Select(n => new
            {
                id = "chat" + n, title = _allFormatted ? "01/01/2026 - Tema - Assunto" : _chatTitle, create_time = 1000
            }) });
        }
        if (req.Method == HttpMethod.Patch)
        {
            _patches++;
            _precondition = req.Headers.IfMatch.FirstOrDefault()?.Tag;
            return Json(new { });
        }
        if (req.Method == HttpMethod.Post)
        {
            _inferences++;
            _duringGeneration?.Invoke();
            if (_changeChat) _chatTitle = "Alterado pela pessoa";
            if (_changeCodex) _codexTitle = "Alterado pela pessoa";
            if (_fail) return new(HttpStatusCode.ServiceUnavailable);
            return new(HttpStatusCode.OK) { Content = new StringContent("data: {\"type\":\"response.output_text.delta\",\"delta\":\"Tema - Assunto\"}\n") };
        }
        var response = Json(new
        {
            conversation_id = uri.Segments.Last(), title = _chatTitle, current_node = "one", update_time = 2000,
            mapping = new { one = new { parent = (string?)null,
                message = new { author = new { role = "user" }, content = new { parts = new[] { "Trecho suficientemente longo da conversa" } } } } }
        });
        response.Headers.ETag = new("\"version1\"");
        return response;
    }

    private Task<JsonElement> Rpc(string method, JsonNode args, CancellationToken ct)
    {
        object Thread(string id) => new { id, name = _codexTitle, source = "cli", originator = "codex_cli_rs",
            createdAt = 1000, updatedAt = 2000, preview = "Mensagem sintética" };
        if (method == "thread/list") return Task.FromResult(JsonSerializer.SerializeToElement(new
            { data = Enumerable.Range(0, _codexCount).Select(i => Thread("code" + i)) }));
        if (method == "thread/read") return Task.FromResult(JsonSerializer.SerializeToElement(new
            { thread = Thread(args["threadId"]!.GetValue<string>()) }));
        Assert.Equal("thread/name/set", method);
        _sets++;
        return Task.FromResult(JsonSerializer.SerializeToElement(new { }));
    }

    [Fact]
    public async Task ManualIgnoresOnlyAutomaticToggleAndUsesCurrentVersion()
    {
        _enabled = false;
        _blocked = true;
        Assert.Equal(0, await _renamer.RunOnceAsync());
        Assert.Equal(0, _listReads);
        _blocked = false;
        Assert.Equal(1, await _renamer.RunOnceAsync());
        Assert.Equal("\"version1\"", _precondition);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PolicyChangeDuringGenerationStopsWritesAndSubsequentCalls(bool disable)
    {
        _codexCount = _chatCount = 5;
        _duringGeneration = () => { _enabled = !disable; _blocked = !disable; };
        Assert.Equal(0, await _renamer.RunRoundAsync(automatic: true, default));
        Assert.Equal(1, _inferences);
        Assert.Equal(0, _patches + _sets);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManualRenameDuringInferenceIsNeverOverwritten(bool chat)
    {
        _chatCount = chat ? 1 : 0;
        _codexCount = chat ? 0 : 1;
        _changeChat = chat;
        _changeCodex = !chat;
        Assert.Equal(0, await _renamer.RunOnceAsync());
        Assert.Equal(1, _inferences);
        Assert.Equal(0, _patches + _sets);
    }

    [Fact]
    public async Task BacklogsShareFiveSlotsAndListingIsBounded()
    {
        _chatCount = 5000;
        _codexCount = 50;
        Assert.Equal(5, await _renamer.RunOnceAsync());
        Assert.InRange(_sets, 2, 3);
        Assert.InRange(_patches, 2, 3);
        Assert.Equal(1, _listReads);
        Assert.Equal(5, await _renamer.RunOnceAsync());
        Assert.Equal(5, _sets);
        Assert.Equal(5, _patches);
    }

    [Fact]
    public async Task FormattedHistoryDoesNotRequireFiftyPagesPerRun()
    {
        _chatCount = 5000;
        _allFormatted = true;
        Assert.Equal(0, await _renamer.RunOnceAsync());
        Assert.InRange(_listReads, 1, 2);
        Assert.Equal(0, _inferences);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TransientFailuresExpireOrClearOnModelChange(bool changeModel)
    {
        _fail = true;
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(0, await _renamer.RunOnceAsync());
            Assert.True(_renamer.NextRetryAtUtc > _now);
            if (i < 2) _now = _now.AddHours(5);
        }
        Assert.Equal(3, _inferences);
        _fail = false;
        Assert.Equal(0, await _renamer.RunOnceAsync());
        if (changeModel) _model = "another";
        else _now = _now.AddHours(5);
        Assert.Equal(1, await _renamer.RunOnceAsync());
    }

    [Fact]
    public void ExcerptUsesOnlyVisibleActiveLineageAndRejectsAmbiguity()
    {
        const string json = """
            {"current_node":"a","mapping":{
                "root":{"parent":null,"message":{"author":{"role":"user"},"content":{"parts":["abertura"]}}},
                "x":{"parent":"root","message":{"author":{"role":"assistant"},"metadata":{"is_visually_hidden_from_conversation":true},"content":{"parts":["oculto"]}}},
                "b":{"parent":"root","message":{"author":{"role":"user"},"content":{"parts":["abandonado"]}}},
                "a":{"parent":"x","message":{"author":{"role":"assistant"},"content":{"parts":["ativo"]}}}}}
            """;
        string Excerpt(string text) => ChatGptTitleRenamer.Excerpt(JsonSerializer.Deserialize<JsonElement>(text));
        Assert.Equal("user: abertura\nassistant: ativo", Excerpt(json));
        Assert.Empty(Excerpt(json.Replace("current_node", "missing")));
        Assert.Empty(Excerpt(json.Replace("\"parent\":\"x\"", "\"parent\":\"a\"")));
        Assert.Empty(Excerpt(json.Replace("\"parent\":\"x\"", "\"parent\":\"absent\"")));
    }

    public void Dispose() { _renamer.Dispose(); _client.Dispose(); }
}

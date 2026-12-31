using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Codex;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class CodexRpcTests
{
    private sealed class Peer : TextReader
    {
        private readonly Channel<string> _in = Channel.CreateUnbounded<string>();
        private readonly Channel<JsonElement> _out = Channel.CreateUnbounded<JsonElement>();
        private sealed class Sender(ChannelWriter<JsonElement> writer) : StringWriter
        {
            public override Task WriteLineAsync(ReadOnlyMemory<char> text, CancellationToken ct = default)
                => writer.WriteAsync(JsonSerializer.Deserialize<JsonElement>(text.Span), ct).AsTask();
        }
        public CodexComposerConnection Open(bool quota = false) => new(new Sender(_out.Writer), this, quota);
        public override async ValueTask<string?> ReadLineAsync(CancellationToken ct)
            => await _in.Reader.WaitToReadAsync(ct) ? await _in.Reader.ReadAsync(ct) : null;

        public void End() => _in.Writer.TryComplete();
        public void Line(string text) => _in.Writer.TryWrite(text);
        public void Reply(int id, object result) => Line(JsonSerializer.Serialize(new { id, result }));
        public void Event(string method, object p) => Line(JsonSerializer.Serialize(new { method, @params = p }));
        public async Task<JsonElement> Next(string? method)
        {
            var frame = await _out.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(method, CodexParsers.Str(frame, "method"));
            return frame;
        }
        public Task<AgentPrompt.Result> Run(AgentPrompt.Options options, Action<string> update, CancellationToken ct = default) =>
            CodexComposer.RunAsync("teste", null, null, options, update, ct, _ => Task.FromResult(Open()));
        public async Task<int> Begin()
        {
            var open = await Next("thread/start");
            Reply(open.GetProperty("id").GetInt32(), new { thread = new { id = "thread" } });
            var turn = await Next("turn/start");
            return turn.GetProperty("id").GetInt32();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EofRejectsBothPendingAndFutureCalls(bool quota)
    {
        using var peer = new Peer();
        await using var rpc = peer.Open(quota);
        var pending = rpc.CallAsync("test", new JsonObject(), default);
        await peer.Next("test");
        peer.End();
        await Assert.ThrowsAsync<IOException>(() => pending.WaitAsync(TimeSpan.FromSeconds(3)));
        await Assert.ThrowsAsync<IOException>(() => rpc.CallAsync("late", new JsonObject(), default).WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServerRequestWithSameIdAndBadNotificationsDoNotCompleteOrBreakCalls(bool quota)
    {
        using var peer = new Peer();
        await using var rpc = peer.Open(quota);
        rpc.Notification += (_, _) => throw new InvalidOperationException();
        rpc.Request = (_, _, _) => Task.FromResult<JsonNode>(new JsonObject());
        var pending = rpc.CallAsync("test", new JsonObject(), default);
        await peer.Next("test");
        peer.Line("""{"id":1,"method":"confirm","params":{}}""");
        Assert.True((await peer.Next(null)).TryGetProperty("result", out _));
        peer.Line("""{"id":1}""");
        peer.Line("""{"id":"1","result":"foreign"}""");
        peer.Line("""{"id":1,"method":42}""");
        peer.Line("""{malformed""");
        peer.Event("bad", 0);
        peer.Reply(1, "own");
        Assert.Equal("own", (await pending.WaitAsync(TimeSpan.FromSeconds(3))).GetString());
    }

    [Fact]
    public async Task InterleavedThreadsTurnsAndItemsAreCorrelatedEvenBeforeStartAcknowledgement()
    {
        using var peer = new Peer();
        var updates = new List<string>();
        var result = peer.Run(AgentPrompt.Options.None, updates.Add);
        int id = await peer.Begin();
        peer.Event("item/agentMessage/delta", new { threadId = "thread", turnId = "other", itemId = "m", delta = "Outro" });
        peer.Event("item/agentMessage/delta", new { threadId = "thread", turnId = "turn", itemId = "m", delta = "Bom " });
        peer.Event("turn/completed", new { threadId = "thread", turn = new { id = "other", status = "completed" } });
        peer.Reply(id, new { turn = new { id = "turn" } });
        peer.Event("item/completed", new { threadId = "foreign", turnId = "turn", item = new { type = "agentMessage", id = "m", text = "Outro" } });
        peer.Event("item/completed", new { threadId = "thread", turnId = "turn", item = new { type = "agentMessage", id = "m", text = "Bom dia" } });
        peer.Event("item/agentMessage/delta", new { threadId = "thread", turnId = "turn", itemId = "m", delta = "tardio" });
        peer.Event("turn/completed", new { threadId = "thread", turn = new { id = "turn", status = "completed" } });
        var answer = await result.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(answer.Error);
        Assert.Equal("Bom dia", answer.Text);
        Assert.Equal(["Bom ", "Bom dia"], updates);
    }

    [Fact]
    public async Task CancelDuringStartWaitsForTheAckAndInterruptsOnlyItsTurn()
    {
        using var peer = new Peer();
        using var ct = new CancellationTokenSource();
        var result = peer.Run(AgentPrompt.Options.None, _ => { }, ct.Token);
        int id = await peer.Begin();
        ct.Cancel();
        peer.Event("turn/started", new { threadId = "thread", turn = new { id = "foreign" } });
        peer.Reply(id, new { turn = new { id = "own" } });
        var interrupt = await peer.Next("turn/interrupt");
        Assert.Equal("own", interrupt.GetProperty("params").GetProperty("turnId").GetString());
        Assert.Equal("thread", interrupt.GetProperty("params").GetProperty("threadId").GetString());
        peer.Reply(interrupt.GetProperty("id").GetInt32(), new { });
        Assert.Equal("Interrompido", (await result.WaitAsync(TimeSpan.FromSeconds(5))).Error);
    }

    [Fact]
    public async Task UnacknowledgedStartDoesNotRetryOrClaimThatNoTurnStarted()
    {
        using var peer = new Peer();
        var result = peer.Run(AgentPrompt.Options.None, _ => { });
        await peer.Begin();
        peer.End();
        var answer = await result.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(answer.Error);
        Assert.Contains("reenviar", answer.Notice);
        Assert.Equal("thread", answer.SessionId);
    }

    [Theory]
    [InlineData(false, false, "read-only")]
    [InlineData(false, true, "read-only")]
    [InlineData(true, false, "workspace-write")]
    [InlineData(true, true, "danger-full-access")]
    public async Task AdditionalRootsRespectTheSelectedSandbox(bool edits, bool full, string sandbox)
    {
        using var peer = new Peer();
        string a = Directory.CreateTempSubdirectory("wsb-dirs-").FullName;
        string b = Directory.CreateDirectory(Path.Combine(a, "B")).FullName;
        try
        {
            var o = AgentPrompt.Options.None with { AllowEdits = edits, FullAccess = full, WorkDir = a, ExtraDirs = [a, b, b] };
            var result = peer.Run(o, _ => { });
            var frame = await peer.Next("thread/start");
            var settings = frame.GetProperty("params");
            Assert.Equal(a, settings.GetProperty("cwd").GetString());
            Assert.Equal(sandbox, settings.GetProperty("sandbox").GetString());
            var config = settings.GetProperty("config");
            if (sandbox == "workspace-write")
                Assert.Equal(b, Assert.Single(config.GetProperty("sandbox_workspace_write").GetProperty("writable_roots").EnumerateArray()).GetString());
            else Assert.False(config.TryGetProperty("sandbox_workspace_write", out _));
            peer.End();
            await result.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { Directory.Delete(b); Directory.Delete(a); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnavailableExplicitDirectoryPreventsLaunch(bool main)
    {
        string absent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var options = AgentPrompt.Options.None with { WorkDir = main ? absent : null, ExtraDirs = main ? [] : [absent] };
        bool called = false;
        var answer = await CodexComposer.RunAsync("t", null, null, options, _ => { }, default,
            _ => { called = true; throw new InvalidOperationException(); });
        Assert.False(called);
        Assert.Contains(absent, answer.Error);
    }
}

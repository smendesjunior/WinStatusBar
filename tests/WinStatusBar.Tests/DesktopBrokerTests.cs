using WinStatusBar.Core.Ai;
using WinStatusBar.ExecutorExpansion;
using WinStatusBar.Services;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class DesktopBrokerTests
{
    private const string Remote = @"\\alfa\docs";
    private sealed class FakeNetwork(params NetworkMapping[] current) : INetworkBackend
    {
        public int Effects;
        public Action? OnList, OnEffect;
        public NetworkMapping[] Rows = current;
        public IReadOnlyList<NetworkMapping> List() { OnList?.Invoke(); return Rows; }
        private int Change() { Effects++; OnEffect?.Invoke(); return 0; }
        public int Connect(string drive, string remote, bool persistent, bool promptCredentials, nint owner) => Change();
        public int Restore(string drive, nint owner) => Change();
        public int Disconnect(string drive, bool removeProfile) => Change();
    }

    [Fact]
    public void SessionDisconnectMustPreserveTheOriginalProfile()
    {
        var provider = new FakeNetwork(new NetworkMapping("X:", Remote, true, true));
        provider.OnEffect = () => provider.Rows = [];
        var result = new NetworkMappings(provider, accessProbe: _ => true).Execute(
            new("system", Op: "network_disconnect", Path: Remote, Name: "X:"));
        Assert.Equal(DesktopStatus.Partial, result.Outcome());
        Assert.Equal(1, provider.Effects);
    }

    [Fact]
    public void ReconnectWithoutTheOriginalProfileIsUnconfirmed()
    {
        var provider = new FakeNetwork(new NetworkMapping("X:", Remote, false, true));
        provider.OnEffect = () => provider.Rows = [new("X:", Remote, true, false)];
        var result = new NetworkMappings(provider, accessProbe: _ => true).Execute(
            new("system", Op: "network_reconnect", Path: Remote, Name: "X:"));
        Assert.Equal(DesktopStatus.Partial, result.Outcome());
        Assert.Equal(1, provider.Effects);
    }

    [Theory]
    [InlineData("Configure a unidade X")]
    [InlineData("Mapeie X na pasta solicitada")]
    public async Task NetworkAccessCannotCompleteARequestedChange(string prompt)
    {
        var calls = 0;
        var result = await DesktopAgentLoop.RunAsync(prompt, AgentPrompt.Options.None,
            (_, _, _, _) => Task.FromResult(new AgentPrompt.Result(++calls == 1
                ? "```winstatusbar-desktop\n{\"steps\":[{\"action\":\"system\",\"op\":\"network_access\"}],\"final\":\"Mapeada!\"}\n```" : "Mapeada!", null, null)),
            (_, _) => Task.FromResult(new DesktopActionResult("Raiz acessível.")), _ => { }, default);
        Assert.DoesNotContain("Mapeada!", result.Text);
        Assert.Contains("confirmar", result.Text);
    }

    [Fact]
    public async Task PartialMutationReceiptIsUncertainAndCached()
    {
        var runner = new VerifiedPlanRunner();
        var id = Guid.NewGuid().ToString();
        var count = 0;
        Task<DesktopActionResult> EffectOnce(DesktopActionRequest request, CancellationToken ct)
        {
            count++;
            return Task.FromResult(new DesktopActionResult("Indeterminado.", Success: false, Status: DesktopStatus.Partial));
        }
        PlanStep[] steps = [new("x", new("file", Op: "append"), Effect.Mutation, [])];
        var first = await runner.RunAsync(id, steps, EffectOnce);
        var second = await runner.RunAsync(id, steps, EffectOnce);
        Assert.Equal(ReceiptState.Uncertain, Assert.Single(first.Steps).State);
        Assert.Equal(first.Steps[0], second.Steps[0]);
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData("network_map")]
    [InlineData("network_disconnect")]
    [InlineData("network_reconnect")]
    public void NeverModifyADifferentRememberedDestination(string op)
    {
        var row = WindowsNetworkBackend.WithConnection("X:", Remote, @"\\outro\perfil");
        Assert.Equal(@"\\outro\perfil", row.RememberedRemote);
        Assert.False(row.Persistent);
        var provider = new FakeNetwork(row);
        var result = new NetworkMappings(provider, accessProbe: _ => true).Execute(
            new("system", Op: op, Path: Remote, Name: "X:", Scope: "persistent"));
        Assert.Equal(DesktopStatus.Blocked, result.Outcome());
        Assert.Equal(0, provider.Effects);
    }

    [Theory]
    [InlineData("network_map")]
    [InlineData("network_disconnect")]
    [InlineData("network_reconnect")]
    public void CancelWhileInventoryIsBlockedPreventsMutation(string op)
    {
        using var cancel = new CancellationTokenSource();
        var provider = new FakeNetwork(new NetworkMapping("X:", Remote, op == "network_disconnect", true))
        { OnList = cancel.Cancel };
        var mappings = new NetworkMappings(provider, accessProbe: _ => true);
        Assert.ThrowsAny<OperationCanceledException>(() => mappings.Execute(
            new("system", Op: op, Path: Remote, Name: "X:", Scope: "persistent"), cancel.Token));
        Assert.Equal(0, provider.Effects);
    }

    [Fact]
    public void ACancelledOrFailedReadbackIsNotASuccess()
    {
        using var cancel = new CancellationTokenSource();
        var provider = new FakeNetwork { OnEffect = cancel.Cancel };
        var result = new NetworkMappings(provider, accessProbe: _ => true).Execute(
            new("system", Op: "network_map", Path: Remote, Name: "X:"), cancel.Token);
        Assert.Equal(DesktopStatus.Partial, result.Outcome());
        Assert.Equal(1, provider.Effects);
    }

    private sealed class FailingWriter : StringWriter
    {
        public int Effects;
        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            Effects++;
            return Task.CompletedTask;
        }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.FromException(new IOException());
    }

    [Fact]
    public async Task FailedFlushAfterDeliveryNeverResends()
    {
        using var writer = new FailingWriter();
        using var reader = new StringReader("");
        var result = await DesktopControlClient.ExchangeAsync(new("file", Op: "append"), writer, reader, default);
        Assert.Equal(1, writer.Effects);
        Assert.False(result.Success);
        Assert.Equal(DesktopStatus.Partial, result.Outcome());
    }

    private sealed class ReplyReader(StringWriter sent, bool matching) : StringReader("")
    {
        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            var request = System.Text.Json.JsonSerializer.Deserialize<DesktopDelivery>(sent.ToString())!;
            Assert.NotEqual(Guid.Empty, request.Id);
            Assert.Equal("append", request.Request.Op);
            return ValueTask.FromResult<string?>(System.Text.Json.JsonSerializer.Serialize(
                new DesktopReceipt(matching ? request.Id : Guid.NewGuid(), new("Confirmado"))));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyMatchingDeliveryReceiptsCanConfirmAMutation(bool matching)
    {
        using var writer = new StringWriter();
        using var reader = new ReplyReader(writer, matching);
        var result = await DesktopControlClient.ExchangeAsync(new("file", Op: "append"), writer, reader, default);
        Assert.Equal(matching ? DesktopStatus.Done : DesktopStatus.Partial, result.Outcome());
    }

    [Fact]
    public async Task NoFollowUpMutationAfterUncertainDelivery()
    {
        int effects = 0;
        var result = await DesktopAgentLoop.RunAsync("Execute a tarefa", AgentPrompt.Options.None,
            (_, _, _, _) => Task.FromResult(new AgentPrompt.Result(
                "```winstatusbar-desktop\n{\"action\":\"file\",\"op\":\"append\",\"path\":\"a.txt\",\"text\":\"x\"}\n```", null, null)),
            (a, _) =>
            {
                if (a.Action == "context") return Task.FromResult(new DesktopActionResult("ok"));
                effects++;
                return Task.FromResult(DesktopStatus.Unconfirmed("Falha no envio."));
            }, _ => { }, default);
        Assert.Equal(1, effects);
        Assert.Contains("Falha no envio", result.Text);
    }
}

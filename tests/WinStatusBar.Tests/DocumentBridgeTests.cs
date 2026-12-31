using System.Text.Json;
using WinStatusBar.ExecutorExpansion;
using WinStatusBar.ExecutorExpansion.Transport;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class DocumentBridgeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("wsb-document-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task BridgeStopsReplayAcrossGuidFormatsAndRestart()
    {
        var id = Guid.NewGuid();
        int calls = 0;
        var request = JsonSerializer.SerializeToElement(new { document = "synthetic" });
        Task<BridgeAnswer> Handler(JsonElement _, CancellationToken ct)
            => Task.FromResult(new BridgeAnswer(true, "concluída", (++calls).ToString()));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using (var server = new InProcessBridgeServer("test-replay", _dir, Handler))
        {
            var unknown = await InProcessBridgeClient.StatusAsync(server.Endpoint, id.ToString(), deadline.Token);
            Assert.False(unknown.Success);
            Assert.Equal(0, calls);
            var a = await InProcessBridgeClient.SendAsync(server.Endpoint, id.ToString("D"), request, deadline.Token);
            var b = await InProcessBridgeClient.SendAsync(server.Endpoint, id.ToString("B").ToUpperInvariant(), request, deadline.Token);
            Assert.Equal(a, b);
            Assert.Equal(a, await InProcessBridgeClient.StatusAsync(server.Endpoint, id.ToString("N"), deadline.Token));
            var conflict = await InProcessBridgeClient.SendAsync(server.Endpoint, id.ToString("N"), JsonSerializer.SerializeToElement(42), deadline.Token);
            Assert.False(conflict.Success);
        }
        await using var next = new InProcessBridgeServer("test-replay", _dir, Handler);
        var replay = await InProcessBridgeClient.SendAsync(next.Endpoint, id.ToString("N"), request, deadline.Token);
        Assert.False(replay.Success);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExpiredRequestDoesNotReachTheHandler()
    {
        int calls = 0;
        await using var server = new InProcessBridgeServer("test-expired", _dir, (_, _) =>
            Task.FromResult(new BridgeAnswer(true, "concluída", (++calls).ToString())));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await InProcessBridgeClient.SendAsync(server.Endpoint, Guid.NewGuid().ToString(),
            JsonSerializer.SerializeToElement("synthetic"), deadline.Token, DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.False(result.Success);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task DisconnectCancelsPendingWorkAndBlocksConcurrentEffects()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        await using var server = new InProcessBridgeServer("test-stop", _dir, async (_, ct) =>
        {
            Interlocked.Increment(ref calls);
            using var registration = ct.Register(() => stopped.TrySetResult());
            started.TrySetResult();
            await finish.Task;
            ct.ThrowIfCancellationRequested();
            return new(true, "concluída", "feito");
        });
        try
        {
            var request = JsonSerializer.SerializeToElement(new { document = "synthetic" });
            var task = InProcessBridgeClient.SendAsync(server.Endpoint, Guid.NewGuid().ToString(), request, stop.Token);
            await started.Task.WaitAsync(deadline.Token);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var next = await InProcessBridgeClient.SendAsync(server.Endpoint, Guid.NewGuid().ToString(), request, deadline.Token);
            Assert.False(next.Success);
            Assert.Equal(1, calls);
        }
        finally { finish.TrySetResult(); }
    }

    [Theory]
    [InlineData("<Workspace />")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"Nodes\":null,\"Connectors\":false}")]
    [InlineData("{\"Nodes\":[null,{\"Id\":\"A\",\"NodeType\":\"Text\"}],\"Connectors\":[1]}")]
    public async Task UnknownDynamoCountsAreNotReportedAsEmpty(string text)
    {
        string path = Path.Combine(_dir, "synthetic.dyn");
        await File.WriteAllTextAsync(path, text);
        var result = await DynamoGraphInspection.ReadAsync(path, default);
        Assert.Null(result.NodeCount);
        Assert.Null(result.ConnectorCount);
        Assert.NotEqual("ok", result.Status);
        Assert.NotEmpty(result.Diagnostics);
    }

    [Fact]
    public void DynamoKeepsRootVersionAndRealZeroCounts()
    {
        using var doc = JsonDocument.Parse("""{"Version":"3","View":{"Dynamo":{}},"Nodes":[],"Connectors":[]}""");
        var report = DynamoGraphInspection.Inspect(doc.RootElement);
        Assert.Equal("3", report.Version);
        Assert.Equal(0, report.NodeCount);
        Assert.Equal(0, report.ConnectorCount);
        Assert.Equal("ok", report.Status);
    }
}

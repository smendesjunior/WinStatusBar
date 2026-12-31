using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Codex;
using Xunit;

namespace WinStatusBar.Tests;

public class GatewayBridgeLifetimeTests
{
    private static string Info() => Path.Combine(Path.GetTempPath(), $"wsb-teste-{Guid.NewGuid():N}.json");

    [Fact]
    public void ActivityEndsInFinallyEvenWhenRunnerFails()
    {
        var code = RepoSource.Read("src", "WinStatusBar", "Services", "CodexBridgeHost.cs");
        string tail = code[code.IndexOf("await AgentPrompt.RunAsync(", StringComparison.Ordinal)..];
        Assert.Contains("finally", tail[..tail.IndexOf("ApiActivity.End(", StringComparison.Ordinal)]);
    }

    [Fact]
    public void FailingToWriteManifestReleasesListener()
    {
        string file = Info();
        File.WriteAllText(file, "");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            Assert.ThrowsAny<IOException>(() => CodexModelBridge.Open(listener,
                (_, _, _, _, _) => throw new InvalidOperationException(), Path.Combine(file, "manifest.json")));
            using var check = new TcpListener(IPAddress.Loopback, port);
            check.Start();
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task DisconnectCancelsNonStreamingRequest()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string file = Info();
        using var bridge = CodexModelBridge.Start(async (_, _, _, _, ct) =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            finally { if (ct.IsCancellationRequested) canceled.TrySetResult(); }
            return new("", null, null);
        }, file)!;
        string token = JsonNode.Parse(File.ReadAllText(file))!["token"]!.GetValue<string>();
        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, bridge.Port);
            const string body = """{"model":"winstatusbar-qira","stream":false,"input":[{"type":"message","role":"user","content":"teste"}]}""";
            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $"POST /v1/responses HTTP/1.1\r\nAuthorization: Bearer {token}\r\nContent-Length: {body.Length}\r\n\r\n{body}"));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task ChallengeMustSucceedOnSameSocketAndManifestMustMatchProcess()
    {
        var runs = 0;
        string file = Info();
        using var bridge = CodexModelBridge.Start((_, _, _, _, _) =>
        {
            runs++;
            return Task.FromResult(new AgentPrompt.Result("ok", null, null));
        }, file)!;
        var endpoint = Assert.IsType<BridgeEndpoint>(BridgeEndpoint.Load(file));
        using var http = endpoint.CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", endpoint.Token);
        const string body = """{"model":"winstatusbar-qira","input":[{"type":"message","role":"user","content":"teste"}]}""";
        string url = $"http://127.0.0.1:{endpoint.Port}/v1/responses";
        using var result = await http.PostAsync(url, new StringContent(body));
        Assert.True(result.IsSuccessStatusCode);
        var info = JsonNode.Parse(File.ReadAllText(file))!;
        var original = info.DeepClone();
        try
        {
            info["token"] = new string('A', 48);
            File.WriteAllText(file, info.ToJsonString());
            using var stale = BridgeEndpoint.Load(file)!.CreateClient();
            await Assert.ThrowsAsync<HttpRequestException>(() => stale.PostAsync(url, new StringContent(body)));
            Assert.Equal(1, runs);
            info["started"] = 1L;
            File.WriteAllText(file, info.ToJsonString());
            Assert.Null(BridgeEndpoint.Load(file));
        }
        finally { File.WriteAllText(file, original.ToJsonString()); }
    }

    [Fact]
    public void OlderBridgeDoesNotRemoveReplacementManifestFromSameProcess()
    {
        string file = Info();
        using var first = CodexModelBridge.Start((_, _, _, _, _) => throw new InvalidOperationException(), file)!;
        using var second = CodexModelBridge.Start((_, _, _, _, _) => throw new InvalidOperationException(), file)!;
        first.Dispose();
        Assert.Equal(second.Port, JsonNode.Parse(File.ReadAllText(file))!["port"]!.GetValue<int>());
    }
}

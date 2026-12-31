using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace WinStatusBar.Core.Ai.Codex;

/// <summary>Identifica a instância da ponte e confirma o par no próprio socket antes de liberar o pedido.</summary>
public sealed class BridgeEndpoint
{
    public int Port { get; }
    public string Token { get; }
    private readonly int _pid;
    private readonly long _started;

    private BridgeEndpoint(int port, string token, int pid, long started)
        => (Port, Token, _pid, _started) = (port, token, pid, started);

    internal static BridgeEndpoint Publish(string file, int port)
    {
        using var process = Process.GetCurrentProcess();
        var endpoint = new BridgeEndpoint(port, Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),
            Environment.ProcessId, process.StartTime.ToUniversalTime().Ticks);
        WithLock(() => CodexIntegration.WriteAtomic(file, new JsonObject
        {
            ["port"] = port, ["token"] = endpoint.Token, ["pid"] = endpoint._pid, ["started"] = endpoint._started,
        }.ToJsonString()));
        return endpoint;
    }

    public static BridgeEndpoint? Load(string file)
    {
        try
        {
            if (!File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject info) return null;
            int port = info["port"]!.GetValue<int>(), pid = info["pid"]!.GetValue<int>();
            string token = info["token"]!.GetValue<string>();
            long started = info["started"]!.GetValue<long>();
            if (port is < 1 or > 65535 || pid <= 0 || token.Length != 48 || !token.All(Uri.IsHexDigit)) return null;
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == started
                ? new BridgeEndpoint(port, token, pid, started) : null;
        }
        catch { return null; }
    }

    internal void Remove(string file)
    {
        try
        {
            WithLock(() =>
            {
                if (Load(file) is { } current && current._pid == _pid && current._started == _started &&
                    current.Port == Port && current.Token == Token) File.Delete(file);
            });
        }
        catch { }
    }

    private static void WithLock(Action change)
    {
        using var gate = new Mutex(false, @"Local\WinStatusBar.CodexBridge.Manifest");
        try { if (!gate.WaitOne(TimeSpan.FromSeconds(3))) throw new IOException("Manifesto da ponte ocupado."); }
        catch (AbandonedMutexException) { }
        try { change(); }
        finally { gate.ReleaseMutex(); }
    }

    internal const string Hello = "WSB/1 ";
    internal byte[] Proof(string challenge) =>
        HMACSHA256.HashData(Encoding.ASCII.GetBytes(Token), Encoding.ASCII.GetBytes(Hello + challenge));

    /// <summary>A prova usa um desafio novo. A conexão validada é a mesma usada pelo HttpClient, sem redirecionamento.</summary>
    public HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        ConnectCallback = async (context, ct) =>
        {
            if (context.DnsEndPoint.Host != "127.0.0.1" || context.DnsEndPoint.Port != Port)
                throw new IOException("Endereço da ponte inválido.");
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback, Port, ct);
                var stream = new NetworkStream(socket, ownsSocket: true);
                string challenge = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                await stream.WriteAsync(Encoding.ASCII.GetBytes(Hello + challenge + "\r\n\r\n"), ct);
                byte[] expected = Proof(challenge), received = new byte[expected.Length];
                await stream.ReadExactlyAsync(received, ct);
                if (!CryptographicOperations.FixedTimeEquals(received, expected))
                    throw new IOException("Identidade da ponte não confirmada.");
                return stream;
            }
            catch { socket.Dispose(); throw; }
        },
    }) { Timeout = Timeout.InfiniteTimeSpan };
}

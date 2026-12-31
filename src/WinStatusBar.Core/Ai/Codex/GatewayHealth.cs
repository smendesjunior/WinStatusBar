using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace WinStatusBar.Core.Ai.Codex;

public enum GatewayState { Missing, Online, Unresponsive, Occupied, OtherVersion }

public static class GatewayHealth
{
    public const string ServiceMutex = @"Local\WinStatusBar.CodexIAs.Servico";

    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 16384 };

    public static async Task<GatewayState> CheckAsync(string executable, string version)
    {
        JsonObject? health = null;
        bool refused = false;
        try
        {
            var json = await Http.GetStringAsync($"http://127.0.0.1:{CodexIntegration.GatewayPort}/health").ConfigureAwait(false);
            health = JsonNode.Parse(json) as JsonObject;
        }
        catch (HttpRequestException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
        { refused = true; }
        catch { }
        bool instance;
        try
        {
            instance = Mutex.TryOpenExisting(ServiceMutex, out var handle);
            handle?.Dispose();
        }
        catch { return GatewayState.Occupied; }
        return Classify(health, instance, refused, version, pid =>
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && string.Equals(p.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase);
        });
    }

    internal static GatewayState Classify(JsonObject? health, bool instance, bool refused, string version, Func<int, bool> matches)
    {
        if (health is null) return instance ? GatewayState.Unresponsive : refused ? GatewayState.Missing : GatewayState.Occupied;
        try
        {
            if (!instance || health["app"]?.GetValue<string>() != CodexIntegration.ProcessName ||
                health["pid"]?.GetValue<int>() is not > 0 || !matches(health["pid"]!.GetValue<int>())) return GatewayState.Occupied;
            if (health["versao"]?.GetValue<string>() != version) return GatewayState.OtherVersion;
            return health["status"]?.GetValue<string>() == "ok" ? GatewayState.Online : GatewayState.Unresponsive;
        }
        catch { return GatewayState.Occupied; }
    }

    public static string Notice(GatewayState state) => state switch
    {
        GatewayState.Unresponsive => "O encaminhador está aberto e não responde. Conclua os pedidos do Office e reinicie a sessão do Windows.",
        GatewayState.OtherVersion => "Há outra versão do encaminhador em uso. Conclua os pedidos do Office e reinicie a sessão do Windows.",
        GatewayState.Occupied => $"Não foi possível confirmar o encaminhador na porta {CodexIntegration.GatewayPort}. Verifique se outro aplicativo está usando essa porta.",
        _ => "O encaminhador não confirmou a inicialização. Tente novamente.",
    };
}

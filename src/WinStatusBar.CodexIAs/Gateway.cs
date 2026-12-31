using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using WinStatusBar.Core.Ai.Codex;

namespace CodexIAs;

/// <summary>
/// Encaminhador do Codex (127.0.0.1:11435; só o próprio PC). O Codex manda todos os pedidos para cá
/// (openai_base_url) e cada um segue pelo modelo pedido:
/// - codexias-*: as IAs configuradas na barra, respondidas aqui mesmo (BridgeServer);
/// - openai-minha-api-*: a API pública da OpenAI, pela chave da pessoa (OpenAiKey);
/// - winstatusbar-*: a ponte antiga da barra (conversas antigas do Codex);
/// - o resto (modelos da conta): sem mudança, para onde o Codex já ia (OpenAI ou Ollama), com o mesmo pedido e a mesma
///   autorização.
/// Não registra pedidos, chaves, cabeçalhos nem respostas.
/// </summary>
internal sealed class Gateway : IDisposable
{
    /// <summary>Até aqui o pedido fica na memória e pode ser lido e regravado.</summary>
    internal const int MaxBody = 64 * 1024 * 1024;
    /// <summary>Pedidos maiores (conversas longas, cheias de imagens) vão para um arquivo temporário e seguem em fluxo, sem
    /// regravar, para o destino dos modelos da conta. Acima disso, recusa.</summary>
    private const long HugeBody = 2L * 1024 * 1024 * 1024;
    /// <summary>Quanto do começo do pedido é lido para achar o modelo (o Codex manda "model" primeiro).</summary>
    private const int SniffBytes = 1024 * 1024;
    private static readonly HashSet<string> Hop = new(StringComparer.OrdinalIgnoreCase)
        { "connection", "proxy-connection", "keep-alive", "transfer-encoding", "te", "trailer", "upgrade", "host", "content-length", CodexIntegration.CommandHeader };
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.None, UseCookies = false, AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(20), PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
    }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Comando interno (/codexias/&lt;nome&gt;): devolve o código e o corpo da resposta.</summary>
    public delegate Task<(int Code, JsonNode Body)> Command(string name, JsonNode? body, CancellationToken ct);

    private readonly TcpListener _listener;
    private readonly ModelRegistry _registry;
    private readonly Command _command;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _connections = new(12, 12);
    private readonly GatewayBudget _budget = new();

    private Gateway(TcpListener listener, ModelRegistry registry, Command command) { _listener = listener; _registry = registry; _command = command; }

    /// <summary>Abre a porta 11435. Null quando outro programa já a usa.</summary>
    public static Gateway? Start(ModelRegistry registry, Command command)
    {
        var listener = new TcpListener(IPAddress.Loopback, Paths.GatewayPort);
        listener.Server.ExclusiveAddressUse = true;
        try { listener.Start(64); }
        catch (SocketException ex) { Log.Write($"Encaminhador: porta {Paths.GatewayPort} indisponível ({ex.SocketErrorCode})"); return null; }
        var gateway = new Gateway(listener, registry, command);
        _ = Task.Run(gateway.AcceptLoopAsync);
        return gateway;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                // O backlog do listener absorve o pico sem criar uma tarefa para cada conexão.
                await _connections.WaitAsync(_stop.Token);
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch { _connections.Release(); throw; }
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            _ = Task.Run(async () =>
            {
                try { await HandleAsync(client); }
                finally { _connections.Release(); }
            });
        }
    }

    internal sealed record Request(string Method, string Target, List<KeyValuePair<string, string>> Headers, byte[] Body)
    {
        /// <summary>Corpo maior que <see cref="MaxBody"/>, num arquivo temporário apagado ao fechar (Body fica vazio).</summary>
        public FileStream? Spool { get; init; }
        public IDisposable? Reservation { get; init; }
        public string? Header(string name) => Headers.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
        public string Path => Target.Split('?', 2)[0];
        public string Query => Target.IndexOf('?') is int q and >= 0 ? Target[q..] : "";
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        client.NoDelay = true;
        var stream = client.GetStream();
        Request? request = null;
        try
        {
            using var activity = WinStatusBar.Core.Integration.InstallationActivity.EnterRequest();
            using (var reading = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
            {
                reading.CancelAfter(TimeSpan.FromSeconds(15));
                (request, int code) = await ReadAsync(stream, () => GatewayPeer.Resolve(client.Client), _budget, reading);
                if (request is null)
                {
                    await BridgeServer.PlainAsync(stream, code, code switch
                    {
                        403 => "Acesso local não autorizado", 413 => TooBigMessage, 415 => "Unsupported Content-Encoding",
                        426 => "Use HTTP Responses streaming", 429 => "Encaminhador ocupado. Tente novamente.",
                        _ => "Pedido inválido",
                    });
                    return;
                }
            }
            await RouteAsync(request, stream, client.Client);
        }
        catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020) && request is null)
        {
            try { await BridgeServer.PlainAsync(stream, 503, "Atualização em andamento. Tente novamente em instantes."); }
            catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException) { }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
        catch (Exception ex) { Log.Write("Encaminhador: " + ex.GetType().Name + ": " + ex.Message); }
        finally
        {
            try { request?.Spool?.Dispose(); }
            finally { request?.Reservation?.Dispose(); }
        }
    }

    /// <summary>Valida os metadados e a origem antes de reservar memória ou abrir arquivo temporário.</summary>
    internal static int Validate(Request request, GatewayPeer? peer, out long size)
    {
        size = 0;
        if (!request.Target.StartsWith('/') || request.Target.Any(char.IsControl) ||
            request.Header("Transfer-Encoding") is not null) return 400;
        foreach (var name in new[] { "Host", "Origin", "Content-Length", "Content-Encoding", CodexIntegration.CommandHeader })
            if (request.Headers.Count(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) > 1) return 400;
        if (request.Header("Content-Length") is { } length &&
            !long.TryParse(length, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out size)) return 400;
        if (size > HugeBody) return 413;
        string? origin = request.Header("Origin");
        if (!OriginAllowed(origin, request.Method, request.Path) || !LocalHost(request.Header("Host"))) return 403;
        if (request.Method == "GET" && request.Path is "/health" or "/codexias/saude") return size == 0 ? 0 : 400;
        if (peer is null) return 403;
        if (string.Equals(request.Header("Upgrade"), "websocket", StringComparison.OrdinalIgnoreCase)) return 426;
        string encoding = (request.Header("Content-Encoding") ?? "").ToLowerInvariant();
        if (encoding is not ("zstd" or "identity" or "")) return 415;
        if (request.Path.StartsWith("/codexias/", StringComparison.Ordinal))
        {
            if (request.Header(CodexIntegration.CommandHeader) != CodexIntegration.CommandValue) return 403;
            if (request.Path == "/codexias/modelos" && request.Method == "GET") return size == 0 ? 0 : 400;
            if (request.Path is not ("/codexias/verificar" or "/codexias/sair") || request.Method != "POST") return 404;
            if (!peer.IsComponent) return 403;
            if (encoding == "zstd") return 415;
            return size > 64 * 1024 ? 413 : 0;
        }
        if (origin is not null && (size > MaxBody || encoding == "zstd" ||
            !(request.Path.EndsWith("/responses", StringComparison.Ordinal) ||
              request.Path.EndsWith("/responses/compact", StringComparison.Ordinal)))) return 403;
        return 0;
    }

    internal static async Task<(Request? Request, int Code)> ReadAsync(Stream stream, Func<GatewayPeer?> identify,
        GatewayBudget budget, CancellationTokenSource timeout)
    {
        var ct = timeout.Token;
        var buffer = new byte[16 * 1024];
        int length = 0, headerEnd = -1;
        while (headerEnd < 0)
        {
            if (length == buffer.Length)
            {
                if (buffer.Length >= 64 * 1024) return (null, 400);
                Array.Resize(ref buffer, buffer.Length * 2);
            }
            int n = await stream.ReadAsync(buffer.AsMemory(length), ct);
            if (n == 0) return (null, 400);
            int from = Math.Max(0, length - 3);
            length += n;
            for (int i = from; i + 3 < length; i++)
                if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n') { headerEnd = i; break; }
        }
        var lines = Encoding.Latin1.GetString(buffer, 0, headerEnd).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || first[2] is not ("HTTP/1.0" or "HTTP/1.1")) return (null, 400);
        var headers = new List<KeyValuePair<string, string>>();
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0 || line.Contains('\r') || line.Contains('\n')) return (null, 400);
            headers.Add(new(line[..colon].Trim(), line[(colon + 1)..].Trim()));
        }
        var request = new Request(first[0].ToUpperInvariant(), first[1], headers, []);
        var peer = request.Method == "GET" && request.Path is "/health" or "/codexias/saude" ? null : identify();
        int code = Validate(request, peer, out long size);
        if (code != 0) return (null, code);
        if (peer is null) return (request, 0);
        bool compressed = string.Equals(request.Header("Content-Encoding"), "zstd", StringComparison.OrdinalIgnoreCase);
        var reservation = budget.TryReserve(peer.Pid, size, compressed);
        if (reservation is null) return (null, 429);
        try
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(120));
            var result = await ReadBodyAsync(stream, request, size, buffer, headerEnd, length, ct);
            if (result is null) return (null, 400);
            result = result with { Reservation = reservation };
            reservation = null;
            return (result, 0);
        }
        finally { reservation?.Dispose(); }
    }

    private static async Task<Request?> ReadBodyAsync(Stream stream, Request request, long size, byte[] buffer,
        int headerEnd, int length, CancellationToken ct)
    {
        int buffered = length - headerEnd - 4;
        if (size > MaxBody)
        {
            var spool = new FileStream(Path.Combine(Path.GetTempPath(), "WinStatusBar-codex-" + Guid.NewGuid().ToString("N") + ".tmp"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            try
            {
                await spool.WriteAsync(buffer.AsMemory(headerEnd + 4, (int)Math.Min(size, buffered)), ct);
                var part = new byte[1 << 20];
                while (spool.Length < size)
                {
                    int n = await stream.ReadAsync(part.AsMemory(0, (int)Math.Min(part.Length, size - spool.Length)), ct);
                    if (n == 0) { spool.Dispose(); return null; }
                    await spool.WriteAsync(part.AsMemory(0, n), ct);
                }
                spool.Position = 0;
                return request with { Spool = spool };
            }
            catch { spool.Dispose(); throw; }
        }
        var body = new byte[size];
        int already = Math.Min((int)size, length - headerEnd - 4);
        Array.Copy(buffer, headerEnd + 4, body, 0, already);
        for (int read = already; read < size;)
        {
            int n = await stream.ReadAsync(body.AsMemory(read), ct);
            if (n == 0) return null;
            read += n;
        }
        return request with { Body = body };
    }

    /// <summary>Extensão Threadsmith do Chrome (ID fixo pela chave do manifest): única origem de navegador aceita.</summary>
    internal const string ThreadsmithOrigin = "chrome-extension://gihoepdegmhnmkahjndjjkfafncbdohb";

    /// <summary>
    /// O cliente local passa também pela identificação do processo. Threadsmith só recebe POST de respostas
    /// para as IAs da barra (modelos "codexias-"), nunca comandos internos nem a conta do Codex.
    /// </summary>
    internal static bool OriginAllowed(string? origin, string method, string path)
    {
        if (origin is null) return true;
        if (!string.Equals(origin, ThreadsmithOrigin, StringComparison.Ordinal)) return false;
        return method == "POST" && !path.StartsWith("/codexias/", StringComparison.Ordinal);
    }

    private static bool LocalHost(string? host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        if (host.EndsWith(":" + Paths.GatewayPort, StringComparison.Ordinal)) host = host[..host.LastIndexOf(':')];
        return host is "127.0.0.1" or "[::1]" || host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Parte do caminho depois do endereço base do Codex ("/v1/responses" → "/responses"); null se não é dele.</summary>
    internal static string? Rest(string path, string basePath)
    {
        foreach (var prefix in new[] { basePath.TrimEnd('/'), "/v1", "/api/codex/v1" }.Where(p => p.Length > 0).Distinct())
            if (path.StartsWith(prefix + "/", StringComparison.Ordinal)) return path[prefix.Length..];
        return null;
    }

    /// <summary>Descomprime o pedido; null quando é inválido ou, com <paramref name="tooBig"/>, maior que <see cref="MaxBody"/>.</summary>
    internal static byte[]? Unzstd(byte[] body, out bool tooBig)
    {
        tooBig = false;
        try
        {
            using var input = new MemoryStream(body);
            using var zstd = new ZstdSharp.DecompressionStream(input);
            using var output = new MemoryStream();
            var chunk = new byte[81920];
            int n;
            while ((n = zstd.Read(chunk, 0, chunk.Length)) > 0)
            {
                output.Write(chunk, 0, n);
                if (output.Length > MaxBody) { tooBig = true; return null; }
            }
            return output.ToArray();
        }
        catch { return null; }
    }

    internal const string TooBigMessage = "Conversa grande demais para as IAs da barra (mais de 64 MB). Comece uma conversa nova no Codex ou use um modelo da sua conta.";

    /// <summary>Modelo pedido, lido só do começo do JSON (o Codex manda "model" primeiro); null se não aparece nesse trecho.</summary>
    internal static string? SniffModel(Stream source)
    {
        var buffer = new byte[SniffBytes];
        int length = 0, n;
        while (length < buffer.Length && (n = source.Read(buffer, length, buffer.Length - length)) > 0) length += n;
        var reader = new System.Text.Json.Utf8JsonReader(buffer.AsSpan(0, length), isFinalBlock: length < buffer.Length, state: default);
        try
        {
            if (!reader.Read() || reader.TokenType != System.Text.Json.JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType == System.Text.Json.JsonTokenType.PropertyName)
            {
                bool isModel = reader.ValueTextEquals("model");
                if (!reader.Read()) return null;
                if (isModel) return reader.TokenType == System.Text.Json.JsonTokenType.String ? reader.GetString() : null;
                if (reader.TokenType is System.Text.Json.JsonTokenType.StartObject or System.Text.Json.JsonTokenType.StartArray && !reader.TrySkip()) return null;
            }
        }
        catch (System.Text.Json.JsonException) { }
        return null;
    }

    /// <summary>Destino dos modelos da conta: para onde o Codex já ia (OpenAI ou Ollama).</summary>
    private static (string Url, string Where) AccountUpstream(Request request, CodexIntegration.State state, string? rest)
    {
        string url;
        if (state.Upstream is { Length: > 0 } upstream)
            url = rest is not null ? upstream.TrimEnd('/') + rest + request.Query : new Uri(upstream).GetLeftPart(UriPartial.Authority) + request.Target;
        else
        {
            string openAi = request.Header("chatgpt-account-id") is not null ? "https://chatgpt.com/backend-api/codex" : "https://api.openai.com/v1";
            url = openAi + (rest ?? request.Path) + request.Query;
        }
        string where = state.Upstream is { } up && up.Contains("127.0.0.1:11434", StringComparison.Ordinal) ? "o Ollama" : "a OpenAI";
        return (url, where);
    }

    /// <summary>
    /// Pedido maior que <see cref="MaxBody"/> (no arquivo temporário ou, comprimido, na memória): só os modelos da conta o
    /// recebem, byte a byte e em fluxo, como chegou. As IAs da barra precisam ler a conversa inteira e recusam.
    /// </summary>
    private async Task RouteHugeAsync(Request request, Stream raw, bool zstd, NetworkStream stream, Socket socket)
    {
        string? model;
        raw.Position = 0;
        try
        {
            if (zstd) { using var plain = new ZstdSharp.DecompressionStream(raw, leaveOpen: true); model = SniffModel(plain); }
            else model = SniffModel(raw);
        }
        catch { model = null; }
        raw.Position = 0;
        long mb = raw.Length / (1024 * 1024);
        if (model is null || model.StartsWith(CodexCatalog.Prefix, StringComparison.Ordinal) || model.StartsWith("winstatusbar-", StringComparison.Ordinal) || OpenAiKey.IsAlias(model))
        {
            Log.Write($"Pedido do Codex de {mb} MB para {(model is null ? "modelo não identificado" : "IA da barra")}: recusado (conversa grande demais)");
            await BridgeServer.PlainAsync(stream, 413, TooBigMessage);
            return;
        }
        var state = CodexIntegration.LoadState();
        var (url, where) = AccountUpstream(request, state, Rest(request.Path, state.BasePath));
        Log.Write($"Pedido grande do Codex ({mb} MB{(zstd ? " comprimido" : "")}) repassado em fluxo para {where}");
        await ForwardAsync(request.Method, url, request.Headers, new StreamContent(raw, 1 << 20), stream, socket, where);
    }

    private async Task RouteAsync(Request request, NetworkStream stream, Socket socket)
    {
        if (request.Method == "GET" && request.Path is "/health" or "/codexias/saude")
        {
            await BridgeServer.JsonAsync(stream, new JsonObject { ["status"] = "ok", ["app"] = "WinStatusBar.CodexIAs", ["versao"] = Program.Version, ["pid"] = Environment.ProcessId, ["ativos"] = _budget.Active });
            return;
        }
        string? origin = request.Header("Origin");
        if (request.Path.StartsWith("/codexias/", StringComparison.Ordinal))
        {
            JsonNode? body = null;
            try { if (request.Body.Length > 0) body = JsonNode.Parse(request.Body) as JsonObject ?? throw new System.Text.Json.JsonException(); }
            catch (System.Text.Json.JsonException) { await BridgeServer.PlainAsync(stream, 400, "Pedido inválido"); return; }
            var (code, answer) = await LocalRequest.RunAsync(socket, _stop.Token,
                ct => _command(request.Path["/codexias/".Length..], body, ct));
            await BridgeServer.JsonAsync(stream, answer, code);
            return;
        }

        byte[] decoded = request.Body;
        string encoding = (request.Header("Content-Encoding") ?? "identity").Trim().ToLowerInvariant();
        if (request.Spool is { } spool) { await RouteHugeAsync(request, spool, encoding == "zstd", stream, socket); return; }
        if (encoding == "zstd")
        {
            if (Unzstd(request.Body, out bool tooBig) is not { } plain)
            {
                if (tooBig) { await RouteHugeAsync(request, new MemoryStream(request.Body, writable: false), zstd: true, stream, socket); return; }
                await BridgeServer.PlainAsync(stream, 400, "Invalid compressed request");
                return;
            }
            decoded = plain;
        }
        JsonObject? payload = null;
        if (decoded.Length > 0)
        {
            try { payload = JsonNode.Parse(decoded) as JsonObject; }
            catch { if (request.Method == "POST") { await BridgeServer.PlainAsync(stream, 400, "Invalid JSON request"); return; } }
        }
        string model = payload?["model"] is JsonValue v && v.TryGetValue<string>(out var m) ? m : "";
        var state = CodexIntegration.LoadState();
        string? rest = Rest(request.Path, state.BasePath);

        if (origin is not null && !model.StartsWith(CodexCatalog.Prefix, StringComparison.Ordinal))
        { await BridgeServer.PlainAsync(stream, 403, "Local application access only"); return; }

        if (model.StartsWith(CodexCatalog.Prefix, StringComparison.Ordinal))
        {
            if (rest is not ("/responses" or "/responses/compact") || payload is null) { await BridgeServer.PlainAsync(stream, 400, "Endpoint unavailable for these models"); return; }
            if (rest == "/responses/compact")
            {
                JsonObject compact;
                try { compact = BridgeServer.Compact(payload); }
                catch (Exception ex) when (BridgeServer.BadShape(ex)) { await BridgeServer.PlainAsync(stream, 400, BridgeServer.BadShapeMessage); return; }
                await BridgeServer.JsonAsync(stream, compact);
                return;
            }
            if (CompactionV2.Requested(payload))
            {
                try { await CompactionV2.RespondAsync(stream, model, payload); }
                catch (Exception ex) when (BridgeServer.BadShape(ex)) { await BridgeServer.PlainAsync(stream, 400, BridgeServer.BadShapeMessage); }
                return;
            }
            await BridgeServer.RespondAsync(stream, socket, model, _registry.Resolve(model), payload, _stop.Token);
            return;
        }
        if (model.StartsWith("winstatusbar-", StringComparison.Ordinal))
        {
            if (rest is not ("/responses" or "/responses/compact") || payload is null) { await BridgeServer.PlainAsync(stream, 400, "Endpoint unavailable for these models"); return; }
            if (BridgeEndpoint.Load(Path.Combine(Paths.LocalAppData, "WinStatusBar", "codex-bridge.json")) is not { } bar) { await BridgeServer.PlainAsync(stream, 503, "A barra WinStatusBar não está aberta. Abra a barra e tente de novo."); return; }
            // Só o pedido decodificado: a autorização da conta do ChatGPT nunca vai para a barra.
            using var bridge = bar.CreateClient();
            await ForwardAsync("POST", $"http://127.0.0.1:{bar.Port}/v1{rest}", Json(payload, bar.Token),
                new ByteArrayContent(Encoding.UTF8.GetBytes(payload.ToJsonString())), stream, socket, "a barra", bridge);
            return;
        }
        if (OpenAiKey.IsAlias(model) && payload is not null)
        {
            if (rest is not ("/responses" or "/responses/compact")) { await BridgeServer.PlainAsync(stream, 400, "Endpoint unavailable for OpenAI API alias"); return; }
            if (OpenAiKey.Get() is not { } key) { await BridgeServer.PlainAsync(stream, 401, "Chave da API OpenAI não cadastrada neste PC. Cadastre a chave e tente de novo."); return; }
            JsonObject api;
            CompactionV2.Unwrap(payload);
            try { api = OpenAiKey.Rewrite(payload); }
            catch (Exception ex) when (BridgeServer.BadShape(ex)) { await BridgeServer.PlainAsync(stream, 400, BridgeServer.BadShapeMessage); return; }
            // API pública: nunca a autorização da conta do ChatGPT nem os cabeçalhos internos do Codex.
            await ForwardAsync("POST", "https://api.openai.com/v1" + rest, Json(api, key), Encoding.UTF8.GetBytes(api.ToJsonString()), stream, socket, "a API da OpenAI");
            return;
        }

        // Modelos da conta e qualquer outro pedido: para onde o Codex já ia, sem mudança.
        var (url, where) = AccountUpstream(request, state, rest);
        // Conversa compactada antes por uma IA da barra: o resumo vira mensagem comum (a OpenAI recusaria o item marcado).
        // Só nesse caso o pedido é regravado, sem compressão; os demais seguem byte a byte como chegaram.
        if (payload is not null && CompactionV2.Unwrap(payload))
        {
            var headers = request.Headers.Where(h => !h.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase)
                                                     && !h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)).ToList();
            await ForwardAsync(request.Method, url, headers, Encoding.UTF8.GetBytes(payload.ToJsonString()), stream, socket, where);
            return;
        }
        await ForwardAsync(request.Method, url, request.Headers, request.Body, stream, socket, where);
    }

    private static List<KeyValuePair<string, string>> Json(JsonObject payload, string bearer) =>
    [
        new("Authorization", "Bearer " + bearer), new("Content-Type", "application/json"),
        new("Accept", payload["stream"] is JsonValue stream && stream.TryGetValue<bool>(out bool on) && on ? "text/event-stream" : "application/json"),
    ];

    /// <summary>Repassa o pedido e devolve a resposta em fluxo (eventos do streaming chegam ao Codex na hora).</summary>
    private Task ForwardAsync(string method, string url, IEnumerable<KeyValuePair<string, string>> headers, byte[] body,
        NetworkStream stream, Socket socket, string where)
        => ForwardAsync(method, url, headers, body.Length > 0 || method is "POST" or "PUT" or "PATCH" ? new ByteArrayContent(body) : null, stream, socket, where);

    private async Task ForwardAsync(string method, string url, IEnumerable<KeyValuePair<string, string>> headers, HttpContent? content,
        NetworkStream stream, Socket socket, string where, HttpClient? client = null)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        using var finished = new CancellationTokenSource();
        // Se o Codex desistir do pedido, o destino para também (não gasta cota nem tokens à toa).
        var watcher = Task.Run(async () =>
        {
            try
            {
                while (!finished.IsCancellationRequested)
                {
                    await Task.Delay(1000, finished.Token);
                    if (BridgeServer.Closed(socket)) { cancel.Cancel(); return; }
                }
            }
            catch (OperationCanceledException) { }
        });
        bool started = false;
        try
        {
            using var message = new HttpRequestMessage(new HttpMethod(method), url);
            message.Content = content;
            foreach (var (name, value) in headers)
            {
                if (Hop.Contains(name)) continue;
                if (!message.Headers.TryAddWithoutValidation(name, value)) message.Content?.Headers.TryAddWithoutValidation(name, value);
            }
            using var response = await (client ?? Http).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
            var head = new StringBuilder($"HTTP/1.1 {(int)response.StatusCode} {(string.IsNullOrEmpty(response.ReasonPhrase) ? "OK" : response.ReasonPhrase)}\r\n");
            foreach (var h in response.Headers.Concat(response.Content.Headers))
                if (!Hop.Contains(h.Key))
                    foreach (var value in h.Value) head.Append(h.Key).Append(": ").Append(value).Append("\r\n");
            head.Append("Connection: close\r\n\r\n");
            await stream.WriteAsync(Encoding.Latin1.GetBytes(head.ToString()), cancel.Token);
            started = true;
            await using var source = await response.Content.ReadAsStreamAsync(cancel.Token);
            var chunk = new byte[16 * 1024];
            int n;
            while ((n = await source.ReadAsync(chunk, cancel.Token)) > 0)
            {
                await stream.WriteAsync(chunk.AsMemory(0, n), cancel.Token);
                await stream.FlushAsync(cancel.Token);
            }
        }
        catch (Exception ex) when (!started && !cancel.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or IOException)
        {
            await BridgeServer.PlainAsync(stream, 502, where == "o Ollama"
                ? "O Ollama não respondeu (127.0.0.1:11434). Abra o Ollama e tente de novo."
                : $"Encaminhador: {where} não respondeu ({(ex.InnerException ?? ex).Message}). Tente de novo.");
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or HttpRequestException) { }
        finally
        {
            finished.Cancel();
            try { await watcher; } catch { }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); } catch { }
    }
}

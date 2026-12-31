using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinStatusBar.ExecutorExpansion.Transport;

public sealed record BridgeEndpoint(string Product, int ProcessId, long ProcessStartedUtcTicks,
    string Pipe, string Token, DateTimeOffset ExpiresAt, int Protocol = 1)
{
    public bool SupportsStatus { get; init; }
}
public sealed record BridgeCall(string RequestId, string Token, JsonElement Request,
    bool QueryOnly = false, DateTimeOffset? Deadline = null);
public sealed record BridgeAnswer(bool Success, string Status, string Text, string? Data = null);

/// <summary>Local, current-user-only transport; no Autodesk dependency and no off-process API calls.</summary>
public sealed class InProcessBridgeServer : IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime = new(TimeSpan.FromHours(4));
    private readonly Dictionary<Guid, (string Hash, Task<BridgeAnswer> Task)> calls = new();
    // O add-in pode abrir outra ponte no mesmo processo enquanto a API ainda está ocupada.
    private static readonly ConcurrentDictionary<string, byte> busy = new();
    private readonly string receipts;
    private readonly Func<JsonElement, CancellationToken, Task<BridgeAnswer>> execute;
    private readonly string endpointPath;
    private readonly Task loop;
    public BridgeEndpoint Endpoint { get; }
    public InProcessBridgeServer(string product, string directory,
        Func<JsonElement, CancellationToken, Task<BridgeAnswer>> handler)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(product, "^[a-z0-9-]{1,32}$")) throw new ArgumentException("product");
        execute = handler;
        using var process = Process.GetCurrentProcess();
        Endpoint = new(product, Environment.ProcessId, process.StartTime.ToUniversalTime().Ticks,
            "WinStatusBar.Bridge." + product + "." + Guid.NewGuid().ToString("N"),
            Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), DateTimeOffset.UtcNow.AddHours(4)) { SupportsStatus = true };
        receipts = Directory.CreateDirectory(Path.Combine(directory, "receipts")).FullName;
        endpointPath = Path.Combine(directory, product + "-" + Environment.ProcessId + ".json");
        string temporary = endpointPath + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary, JsonSerializer.Serialize(Endpoint), new UTF8Encoding(false));
        File.Move(temporary, endpointPath, true);
        loop = Task.Run(ServeAsync);
    }
    private async Task ServeAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await using var pipe = new NamedPipeServerStream(Endpoint.Pipe, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(lifetime.Token).ConfigureAwait(false);
                using var connection = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                connection.CancelAfter(TimeSpan.FromSeconds(120));
                try
                {
                    using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, true);
                    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
                    string line = await ReadBoundedLineAsync(reader, connection.Token).ConfigureAwait(false);
                    BridgeCall? call;
                    try { call = JsonSerializer.Deserialize<BridgeCall>(line); }
                    catch (JsonException) { continue; }
                    if (call is null || !Guid.TryParse(call.RequestId, out var id) || !Authenticated(call.Token) ||
                        call.Request.ValueKind == JsonValueKind.Undefined) continue;
                    var monitor = WatchDisconnectAsync(reader, connection);
                    BridgeAnswer answer;
                    try { answer = await DispatchAsync(id, call, connection).ConfigureAwait(false); }
                    finally
                    {
                        await connection.CancelAsync().ConfigureAwait(false);
                        await monitor.ConfigureAwait(false);
                    }
                    string encoded = JsonSerializer.Serialize(answer);
                    if (encoded.Length > 4_000_000)
                        encoded = JsonSerializer.Serialize(new BridgeAnswer(false, "parcial", "Resposta excedeu limite de 4 MB; reduza a consulta. Nenhuma mutação deve ser repetida automaticamente."));
                    using var write = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    write.CancelAfter(TimeSpan.FromSeconds(10));
                    await writer.WriteLineAsync(encoded.AsMemory(), write.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or OperationCanceledException or JsonException or UnauthorizedAccessException) { }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            // Delete only this exact session descriptor, never another Revit instance's session.
            try
            {
                var current = JsonSerializer.Deserialize<BridgeEndpoint>(File.ReadAllText(endpointPath));
                if (current?.Pipe == Endpoint.Pipe) File.Delete(endpointPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }
    }
    private static async Task WatchDisconnectAsync(StreamReader reader, CancellationTokenSource connection)
    {
        // Uma só mensagem por conexão. EOF ou mais bytes encerram a autorização.
        try { await reader.ReadAsync(new char[1].AsMemory(), connection.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        catch (IOException) { }
        await connection.CancelAsync().ConfigureAwait(false);
    }

    private async Task<BridgeAnswer> DispatchAsync(Guid id, BridgeCall call, CancellationTokenSource connection)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(call.Request.GetRawText())));
        string marker = Path.Combine(receipts, $"{Endpoint.Product}-{id:N}.stamp");
        if (calls.TryGetValue(id, out var previous))
        {
            if (!call.QueryOnly && previous.Hash != hash) return new(false, "bloqueada", "RequestId pertence a outro pedido.");
            if (!previous.Task.IsCompleted) return new(false, "parcial", "O pedido ainda não terminou. Consulte o mesmo RequestId.");
            return await previous.Task.ConfigureAwait(false);
        }
        if (File.Exists(marker))
            return new(false, "parcial", "Pedido registrado em outra sessão. Resultado incerto, confira o documento sem repetir a operação.");
        if (call.QueryOnly) return new(false, "parcial", "Nenhum recibo nesta sessão. Confira o documento sem repetir a operação.");
        if (calls.Count >= 1000) return new(false, "bloqueada", "Sessão atingiu o limite de pedidos.");
        var remaining = call.Deadline.HasValue ? call.Deadline.Value - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(90);
        if (remaining <= TimeSpan.Zero || remaining > TimeSpan.FromSeconds(1800))
            return new(false, "bloqueada", "Prazo do pedido inválido ou esgotado.");
        connection.CancelAfter(remaining);
        if (!busy.TryAdd(Endpoint.Product, 0))
            return new(false, "bloqueada", "A operação anterior ainda está em andamento. Confira o documento antes de continuar.");
        Task<BridgeAnswer> operation;
        try
        {
            connection.Token.ThrowIfCancellationRequested();
            // Reserva durável e sem conteúdo do documento, credenciais ou resposta da API.
            // Após reinício só o registro de tentativa continua válido, jamais uma permissão de repetição.
            using (var file = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, new { Endpoint.ProcessId, Endpoint.ProcessStartedUtcTicks, Endpoint.Pipe, Hash = hash });
                file.Flush(true);
            }
            var token = connection.Token;
            operation = Task.Run(() => InvokeAsync(call.Request, token));
        }
        catch
        {
            busy.TryRemove(Endpoint.Product, out _);
            throw;
        }
        calls.Add(id, (hash, operation));
        return await operation.WaitAsync(connection.Token).ConfigureAwait(false);
    }

    private async Task<BridgeAnswer> InvokeAsync(JsonElement request, CancellationToken token)
    {
        try
        {
            var current = JsonSerializer.Deserialize<BridgeEndpoint>(File.ReadAllText(endpointPath));
            if (current?.Pipe != Endpoint.Pipe || token.IsCancellationRequested)
                return new(false, "cancelada", "Sessão encerrada antes do início da operação.");
            return await execute(request, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return new(false, "parcial", "Operação interrompida. Confira o estado antes de qualquer repetição."); }
        catch { return new(false, "parcial", "Falha no host. Resultado não confirmado, consulte o estado."); }
        finally { busy.TryRemove(Endpoint.Product, out _); }
    }
    private bool Authenticated(string? token)
    {
        if (token is null || token.Length != Endpoint.Token.Length) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(Endpoint.Token));
    }
    internal static async Task<string> ReadBoundedLineAsync(StreamReader reader, CancellationToken ct, int maximumChars = 65536)
    {
        var text = new StringBuilder(); char[] one = new char[1];
        while (text.Length <= maximumChars)
        {
            if (await reader.ReadAsync(one.AsMemory(), ct).ConfigureAwait(false) == 0) throw new IOException("Conexão encerrada.");
            if (one[0] == '\n') return text.ToString().TrimEnd('\r');
            text.Append(one[0]);
        }
        throw new IOException("Mensagem excede o limite permitido.");
    }
    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        await loop.ConfigureAwait(false);
        lifetime.Dispose();
    }
}

public static class InProcessBridgeClient
{
    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinStatusBar", "Bridges");
    public static BridgeEndpoint[] Discover(string product, string? directory = null)
    {
        directory ??= DefaultDirectory;
        if (!Directory.Exists(directory)) return [];
        var endpoints = new List<BridgeEndpoint>();
        foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                var e = JsonSerializer.Deserialize<BridgeEndpoint>(File.ReadAllText(path));
                if (e is null || e.Product != product || e.Protocol != 1 || e.ExpiresAt <= DateTimeOffset.UtcNow ||
                    !e.Pipe.StartsWith("WinStatusBar.Bridge." + product + ".", StringComparison.Ordinal)) continue;
                using var process = Process.GetProcessById(e.ProcessId);
                if (process.StartTime.ToUniversalTime().Ticks == e.ProcessStartedUtcTicks) endpoints.Add(e);
            }
            catch (Exception e) when (e is IOException or JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
        }
        return endpoints.ToArray();
    }
    public static Task<BridgeAnswer> SendAsync(BridgeEndpoint endpoint, string requestId, JsonElement request, CancellationToken ct,
        DateTimeOffset? deadline = null) =>
        ExchangeAsync(endpoint, requestId, request, false, deadline, ct);

    public static Task<BridgeAnswer> StatusAsync(BridgeEndpoint endpoint, string requestId, CancellationToken ct) =>
        endpoint.SupportsStatus ? ExchangeAsync(endpoint, requestId, JsonSerializer.SerializeToElement<object?>(null), true, null, ct)
            : Task.FromResult(new BridgeAnswer(false, "parcial", "Esta sessão não suporta consulta de recibos. Confira o documento sem repetir o pedido."));

    private static async Task<BridgeAnswer> ExchangeAsync(BridgeEndpoint endpoint, string requestId, JsonElement request,
        bool queryOnly, DateTimeOffset? deadline, CancellationToken ct)
    {
        if (!Guid.TryParse(requestId, out var id) || endpoint.ExpiresAt <= DateTimeOffset.UtcNow) throw new ArgumentException("Sessão/requestId inválido.");
        await using var pipe = new NamedPipeClientStream(".", endpoint.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000, ct).ConfigureAwait(false);
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        string line = JsonSerializer.Serialize(new BridgeCall(id.ToString("D"), endpoint.Token, request, queryOnly, deadline));
        if (line.Length > 65536) throw new ArgumentException("Pedido excede 64 KiB.");
        await writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<BridgeAnswer>(await InProcessBridgeServer.ReadBoundedLineAsync(reader, ct, 4_000_000).ConfigureAwait(false))
            ?? throw new IOException("Resposta inválida do host.");
    }
}

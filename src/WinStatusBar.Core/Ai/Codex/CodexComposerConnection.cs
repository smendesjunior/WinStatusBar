using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace WinStatusBar.Core.Ai.Codex;
/// <summary>Scoped stdio RPC session; never changes global Codex configuration or credentials.</summary>
public sealed class CodexComposerConnection : IAsyncDisposable
{
    private readonly Process? _process;
    private readonly TextWriter _input;
    private readonly TextReader _output;
    private readonly bool _jsonRpc;
    private readonly Lock _gate = new();
    private Exception? _terminal;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly Task _reader;
    private int _id;
    public event Action<string, JsonElement>? Notification;
    public Func<string, JsonElement, CancellationToken, Task<JsonNode>>? Request { get; set; }
    private CodexComposerConnection(Process process) : this(process.StandardInput, process.StandardOutput)
    {
        _process = process;
        _ = process.StandardError.ReadToEndAsync();
    }
    internal CodexComposerConnection(TextWriter input, TextReader output, bool jsonRpc = false)
    {
        _input = input;
        _output = output;
        _jsonRpc = jsonRpc;
        _reader = ReadAsync();
    }
    public static async Task<CodexComposerConnection> OpenAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var exe = CodexAppServerClient.FindCodexExecutable() ?? throw new InvalidOperationException("Codex não encontrado.");
        bool cmd = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
        var psi = new ProcessStartInfo(cmd ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : exe)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true, StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        if (cmd) { psi.ArgumentList.Add("/d"); psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(exe); }
        psi.ArgumentList.Add("app-server"); psi.ArgumentList.Add("--listen"); psi.ArgumentList.Add("stdio://");
        var connection = new CodexComposerConnection(Process.Start(psi) ?? throw new IOException("Falha ao abrir Codex."));
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            await connection.CallAsync("initialize", new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "winstatusbar", ["version"] = "1.0.0" }, ["capabilities"] = new JsonObject { ["experimentalApi"] = true } }, deadline.Token);
            await connection.SendAsync(new JsonObject { ["method"] = "initialized" }, deadline.Token);
            return connection;
        }
        catch { await connection.DisposeAsync(); throw; }
    }
    internal sealed class RequestRejected(string message) : IOException(message);

    public async Task<JsonElement> CallAsync(string method, JsonNode args, CancellationToken ct)
    {
        var message = await CallRawAsync(method, args, ct).ConfigureAwait(false);
        if (message.TryGetProperty("error", out var error)) throw new RequestRejected(error.ToString());
        return message.GetProperty("result");
    }

    internal async Task<JsonElement> CallRawAsync(string method, JsonNode? args, CancellationToken ct)
    {
        int id = Interlocked.Increment(ref _id);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_terminal is { } error) throw error;
            _pending[id] = tcs;
        }
        try
        {
            var request = new JsonObject { ["id"] = id, ["method"] = method };
            if (args is not null) request["params"] = args;
            await SendAsync(request, ct).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally { lock (_gate) _pending.Remove(id); }
    }

    internal async Task SendAsync(JsonObject value, CancellationToken ct)
    {
        if (_jsonRpc) value["jsonrpc"] = "2.0";
        await _write.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_gate) if (_terminal is { } error) throw error;
            await _input.WriteLineAsync(value.ToJsonString().AsMemory(), ct).ConfigureAwait(false);
            await _input.FlushAsync(ct).ConfigureAwait(false);
        }
        finally { _write.Release(); }
    }

    private async Task ReadAsync()
    {
        Exception failure = new IOException("Codex encerrou a conexão.");
        try
        {
            while (await _output.ReadLineAsync(_lifetime.Token).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith('{')) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var message = doc.RootElement;
                    if (message.TryGetProperty("method", out var method))
                    {
                        if (method.ValueKind != JsonValueKind.String || method.GetString() is not { Length: > 0 } name) continue;
                        var args = message.TryGetProperty("params", out var p) ? p.Clone() : default;
                        if (message.TryGetProperty("id", out var requestId))
                        {
                            if (requestId.ValueKind is JsonValueKind.Number or JsonValueKind.String)
                                _ = ReplyAsync(requestId.Clone(), name, args);
                        }
                        else Notify(name, args);
                        continue;
                    }
                    if (!message.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out int n)
                        || message.TryGetProperty("result", out _) == message.TryGetProperty("error", out _)) continue;
                    lock (_gate)
                        if (_pending.TryGetValue(n, out var tcs)) tcs.TrySetResult(message.Clone());
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { }
            }
        }
        catch (Exception ex) { failure = ex; }
        finally
        {
            lock (_gate)
            {
                _terminal = failure;
                foreach (var request in _pending.Values) request.TrySetException(failure);
                _pending.Clear();
            }
            Notify("connection/closed", JsonSerializer.SerializeToElement(new { message = failure.Message }));
        }
    }

    private void Notify(string method, JsonElement args)
    {
        try { Notification?.Invoke(method, args); }
        catch (Exception) { } // Um consumidor de avisos não deve encerrar o leitor de respostas.
    }

    private async Task ReplyAsync(JsonElement id, string method, JsonElement args)
    {
        try
        {
            JsonNode result = Request is not null ? await Request(method, args, _lifetime.Token)
                : method.EndsWith("requestApproval", StringComparison.Ordinal) ? new JsonObject { ["decision"] = "decline" }
                : throw new NotSupportedException("Solicitação não suportada: " + method);
            await SendAsync(new JsonObject { ["id"] = JsonNode.Parse(id.GetRawText()), ["result"] = result }, _lifetime.Token);
        }
        catch (Exception ex)
        {
            try { await SendAsync(new JsonObject { ["id"] = JsonNode.Parse(id.GetRawText()), ["error"] = new JsonObject { ["code"] = -32603, ["message"] = ex.Message } }, _lifetime.Token); } catch { }
        }
    }
    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        try { if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true); } catch { }
        try { await _reader.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        _process?.Dispose();
    }
}

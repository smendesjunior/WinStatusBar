using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinStatusBar.Core.Ai.Claude;
using WinStatusBar.Core.Integration;
using WinStatusBar.Core.Ipc;

// Coletor do WinStatusBar para o Claude Code.
//   hook        → lê o JSON do hook no stdin e encaminha metadados mínimos ao WinStatusBar (Named Pipe). Nada é impresso.
//   statusline  → encaminha os dados da statusLine e imprime a linha de status
//                 (executando em cadeia a statusLine original, se existia — --orig <base64>).
// Nunca falha de forma a atrapalhar o Claude Code: qualquer erro termina com código 0.

string mode = args.Length > 0 ? args[0] : "hook";
long observedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
byte[] inputBytes;
try
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    var ct = deadline.Token;
    inputBytes = await Task.Run(async () =>
    {
        using var stdin = Console.OpenStandardInput();
        return await ClaudeStatusLine.ReadBoundedAsync(stdin, ClaudeStatusLine.MaxInput, ct);
    }, ct).WaitAsync(ct);
}
catch
{
    if (mode.Equals("statusline", StringComparison.OrdinalIgnoreCase))
    {
        try { Console.Write("Claude Code"); Console.Error.WriteLine("WinStatusBar: entrada muito grande ou indisponível."); } catch { }
    }
    return 0;
}

try
{
    string input = Encoding.UTF8.GetString(inputBytes).TrimStart('\uFEFF');
    if (mode.Equals("statusline", StringComparison.OrdinalIgnoreCase))
    {
        var msg = ClaudeEventExtractor.FromStatusLine(input);
        if (msg is not null) msg.Timestamp = observedAt;
        var send = msg is null ? Task.CompletedTask : Task.Run(() => Send(msg));
        var original = OriginalCommand(args);
        using var stdout = Console.OpenStandardOutput();
        // Repasse byte a byte da statusLine original; se ela não existir mais (ex.: app desinstalado) ou falhar,
        // usa a linha própria do WinStatusBar em vez de deixar a statusLine vazia.
        var chained = original.command is not null ? await ClaudeStatusLine.RunAsync(original.command, original.shell, inputBytes) : default;
        var bytes = chained.Bytes ?? Encoding.UTF8.GetBytes(OwnStatusLine(msg));
        stdout.Write(bytes, 0, bytes.Length);
        stdout.Flush();
        if (chained.Error is { } error) Console.Error.WriteLine("WinStatusBar: " + error);
        send.Wait(400);
    }
    else
    {
        var msg = ClaudeEventExtractor.FromHook(input);
        if (msg is not null) { msg.Timestamp = observedAt; Send(msg); }
    }
}
catch { }
return 0;

static void Send(EventMessage msg)
{
    try
    {
        using var client = new NamedPipeClientStream(".", PipeNames.Events, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        client.Connect(250); // se a barra não estiver aberta, desiste rapidamente
        var bytes = JsonSerializer.SerializeToUtf8Bytes(msg, EventMessageContext.Default.EventMessage);
        client.Write(bytes, 0, bytes.Length);
        client.Flush();
    }
    catch { }
}

static (string? command, string? shell) OriginalCommand(string[] args)
{
    int i = Array.FindIndex(args, a => a == "--orig");
    if (i < 0 || i + 1 >= args.Length) return default;
    var original = ClaudeSettingsMerger.DecodeOriginal("--orig " + args[i + 1]);
    string? Get(string key) => original?[key] is JsonValue v && v.TryGetValue<string>(out var c) && !string.IsNullOrWhiteSpace(c) ? c : null;
    return (Get("command"), Get("shell"));
}

static string OwnStatusLine(EventMessage? m)
{
    if (m is null) return "Claude Code";
    var parts = new List<string>();
    if (m.Model is not null) parts.Add(m.Model);
    if (m.ContextUsedPercent is not null) parts.Add($"ctx {Math.Round(m.ContextUsedPercent.Value)}%");
    if (m.FiveHourUsed is not null) parts.Add($"5h {Math.Round(m.FiveHourUsed.Value)}%");
    if (m.SevenDayUsed is not null) parts.Add($"7d {Math.Round(m.SevenDayUsed.Value)}%");
    return parts.Count == 0 ? "Claude Code" : string.Join(" · ", parts);
}

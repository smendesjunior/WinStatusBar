using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai.Codex.ApiResume;

public enum ExecEventKind { ThreadStarted, TurnStarted, Status, AgentMessage, Warning, TurnCompleted, TurnFailed, Error, Other }

/// <summary>Um evento do codex exec --json traduzido: tipo, texto curto (ou a mensagem/erro) e uso do turno.</summary>
public sealed record ExecEvent(ExecEventKind Kind, string? Text = null, TokenUsage? Usage = null)
{
    public string? TurnId { get; init; }
}

/// <summary>Traduz os eventos --json do codex exec (gravados em events.jsonl) em linhas curtas em português.</summary>
public static class CodexExecEvents
{
    public const int CommandMax = 90;

    private static readonly Regex Wrapper = new(
        @"^\s*(?:""[^""]*?(?:powershell|pwsh|cmd)(?:\.exe)?""|\S*?(?:powershell|pwsh|cmd)(?:\.exe)?)\s+(?:-\S+\s+)*?(?:-Command|-c|/c)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Nunca lança: JSON inválido vira Other.</summary>
    public static ExecEvent Parse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(ExecEventKind.Other);
            switch (CodexParsers.Str(root, "type"))
            {
                case "thread.started": return new(ExecEventKind.ThreadStarted, CodexParsers.Str(root, "thread_id"));
                case "turn.started": return new(ExecEventKind.TurnStarted) { TurnId = CodexParsers.Str(root, "turn_id") };
                case "turn.completed":
                    return new(ExecEventKind.TurnCompleted, null,
                        root.TryGetProperty("usage", out var usage) ? CodexParsers.Tokens(usage) ?? new TokenUsage(0, 0, 0, 0) : null) { TurnId = CodexParsers.Str(root, "turn_id") };
                case "turn.failed":
                    return new(ExecEventKind.TurnFailed, root.TryGetProperty("error", out var err) ? CodexParsers.Str(err, "message") ?? err.ToString() : null) { TurnId = CodexParsers.Str(root, "turn_id") };
                case "error":
                    return Error(CodexParsers.Str(root, "message"));
                case "item.started":
                case "item.updated":
                case "item.completed":
                    return root.TryGetProperty("item", out var item) ? Item(item, CodexParsers.Str(root, "type") == "item.completed") : new(ExecEventKind.Other);
                default: return new(ExecEventKind.Other);
            }
        }
        catch (Exception) { return new(ExecEventKind.Other); }
    }

    private static ExecEvent Error(string? message) =>
        IsRecordedModelWarning(message) ? new(ExecEventKind.Warning, message) : new(ExecEventKind.Error, message);

    private static ExecEvent Item(JsonElement item, bool completed)
    {
        switch (CodexParsers.Str(item, "type"))
        {
            case "command_execution":
                return new(ExecEventKind.Status, LocalizedText.F("Executando: {0}", CommandText(CodexParsers.Str(item, "command") ?? "")));
            case "reasoning": return new(ExecEventKind.Status, LocalizedText.T("Pensando…"));
            case "file_change":
                int n = item.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Array ? changes.GetArrayLength() : 0;
                return new(ExecEventKind.Status, LocalizedText.F("Editando {0} arquivo(s)…", Math.Max(1, n)));
            case "web_search": return new(ExecEventKind.Status, LocalizedText.T("Pesquisando na web…"));
            case "mcp_tool_call":
                return new(ExecEventKind.Status, LocalizedText.F("Usando {0}…", CodexParsers.Str(item, "server") ?? CodexParsers.Str(item, "tool") ?? "MCP"));
            case "agent_message":
                return completed ? new(ExecEventKind.AgentMessage, CodexParsers.Str(item, "text")) : new(ExecEventKind.Other);
            case "error": return Error(CodexParsers.Str(item, "message"));
            default: return new(ExecEventKind.Other);
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ApiResumeJob, JsonlCursor> Readers = new();

    /// <summary>Um cursor por execução. Ao reabrir a barra não há identidade salva: relê os eventos
    /// antes de avançar. A leitura final, para classificar o desfecho, continua independente.</summary>
    internal static IReadOnlyList<ExecEvent> ReadNew(string path, ApiResumeJob job)
    {
        void Reset()
        {
            Readers.Remove(job);
            job.EventsOffset = 0;
            job.Detail = job.Summary = job.ApiTurnId = null;
            job.TurnStarted = false;
        }
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (Readers.TryGetValue(job, out var previous)
                && (previous.CompleteOffset != job.EventsOffset || previous.Position?.Matches(file) == false))
                Reset();
            var cursor = Readers.GetValue(job, _ => new JsonlCursor());
            var events = new List<ExecEvent>();
            cursor.Read(file, bytes => events.Add(Parse(Encoding.UTF8.GetString(bytes.Span))));
            job.EventsOffset = cursor.CompleteOffset;
            return events;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            if (Readers.TryGetValue(job, out _)) Reset();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Readers.Remove(job); }
        return [];
    }

    // A sobrecarga por deslocamento também é usada para conferir o arquivo inteiro no fim da execução.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, JsonlPosition> Positions = new(StringComparer.OrdinalIgnoreCase);
    public static IReadOnlyList<ExecEvent> ReadNew(string path, long offset, out long newOffset)
    {
        newOffset = offset;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (offset < 0 || offset > file.Length || offset > 0 && Positions.TryGetValue(path, out var saved)
                && saved.Offset == offset && !saved.Matches(file)) offset = 0;
            var cursor = new JsonlCursor(offset == 0 ? null : JsonlPosition.Capture(file, offset));
            var events = new List<ExecEvent>();
            cursor.Read(file, bytes => events.Add(Parse(Encoding.UTF8.GetString(bytes.Span))));
            newOffset = cursor.CompleteOffset;
            if (Positions.Count >= 256) Positions.Clear();
            Positions[path] = JsonlPosition.Capture(file, newOffset);
            return events;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            Positions.TryRemove(path, out _);
            newOffset = 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return [];
    }

    public static bool IsWriterConflict(string? stderr) =>
        stderr?.Contains("active writer", StringComparison.OrdinalIgnoreCase) == true;

    public static bool IsRecordedModelWarning(string? message) =>
        message?.Contains("This session was recorded with model", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>O comando sem o invólucro powershell/pwsh/cmd e as aspas, em até 90 caracteres.</summary>
    internal static string CommandText(string command)
    {
        string text = Wrapper.Replace(command.Trim(), "", 1).Trim();
        if (text.Length >= 2 && (text[0] == '"' || text[0] == '\'') && text[^1] == text[0]) text = text[1..^1].Trim();
        text = Regex.Replace(text, @"\s+", " ");
        return text.Length > CommandMax ? text[..(CommandMax - 1)] + "…" : text;
    }
}

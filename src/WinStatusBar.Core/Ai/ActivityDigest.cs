using System.Text;
using System.Text.Json;

namespace WinStatusBar.Core.Ai;

public sealed record ActivityStep(string Text, string Status);
public sealed record ActivityUpdate(string Text, DateTimeOffset? At);
public sealed record ActivityDigest(string? Request, IReadOnlyList<ActivityUpdate> Updates,
    IReadOnlyList<ActivityStep> Steps, bool Partial, bool HasTranscript)
{
    /// <summary>Primeiro horário registrado na conversa (início da tarefa), mesmo depois de a barra reiniciar.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    public string? TurnId { get; init; }
    public DateTimeOffset? TurnStartedAt { get; init; }

    private const int TailLimit = 2 * 1024 * 1024;

    /// <summary>
    /// Uma linha do transcript já interpretada: só o que o resumo usa dela (mensagem pública curta, planos e horário).
    /// Antes (até 10/11/2026) o trecho final guardava as linhas brutas — até 2 milhões de caracteres por conversa, com
    /// linhas de centenas de KB no heap de objetos grandes — e o interpretava inteiro de novo a cada mudança do arquivo,
    /// várias vezes por minuto enquanto a IA trabalha. Agora cada linha é lida e interpretada uma única vez.
    /// </summary>
    private sealed class Entry
    {
        public int Chars;                // tamanho da linha original: conta para o limite do trecho final
        public DateTimeOffset? At;
        public List<JsonElement>? Plans; // update_plan / TodoWrite da linha, na ordem
        public string? Text;             // mensagem pública já filtrada (até 1800 caracteres)
        public bool User;
        public bool ResetPlan;
        public string? TurnId;
    }

    // Só a confirmação entra no resumo. As chamadas pendentes acompanham o cursor mesmo quando
    // a linha original já saiu da cauda. Não guardamos o conteúdo das respostas das ferramentas.
    private sealed class PlanCalls
    {
        private readonly List<(string Id, JsonElement Input)> _pending = [];

        public void Clear() => _pending.Clear();

        public void Add(Entry entry, JsonElement input, string? id)
        {
            // Eventos nativos e históricos antigos sem identificador já trazem o plano declarado.
            if (id is null)
            {
                Clear();
                (entry.Plans ??= []).Add(input.Clone());
                return;
            }
            if (string.IsNullOrWhiteSpace(id) || id.Length > 512 || input.GetRawText().Length > 128 * 1024) return;
            _pending.RemoveAll(p => p.Id == id);
            if (_pending.Count >= 16) _pending.RemoveAt(0);
            _pending.Add((id, input.Clone()));
        }

        public void Result(Entry entry, string? id, JsonElement result, bool claude)
        {
            if (id is null || _pending.Count == 0) return;
            int index = _pending.FindIndex(p => p.Id == id);
            if (index < 0) return;
            if (Failed(result) || !claude && (!result.TryGetProperty("output", out var output) || Failed(output)))
            {
                _pending.RemoveAt(index);
                return;
            }
            (entry.Plans ??= []).Add(_pending[index].Input);
            _pending.RemoveRange(0, index + 1); // uma confirmação atrasada não substitui a mais nova
        }

        private static bool Failed(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.String)
            {
                string text = value.GetString()!.TrimStart();
                if (text.StartsWith('{') && text.Length <= 16 * 1024)
                {
                    try { using var doc = JsonDocument.Parse(text); return Failed(doc.RootElement); }
                    catch (JsonException) { return true; }
                }
                return text.StartsWith("Error", StringComparison.OrdinalIgnoreCase)
                    || text.StartsWith("Failed", StringComparison.OrdinalIgnoreCase);
            }
            if (value.ValueKind != JsonValueKind.Object) return value.ValueKind is JsonValueKind.Null or JsonValueKind.False;
            return value.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True
                || value.TryGetProperty("isError", out error) && error.ValueKind == JsonValueKind.True
                || value.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False
                || value.TryGetProperty("error", out error) && error.ValueKind is not (JsonValueKind.Null or JsonValueKind.False)
                || value.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object && Failed(metadata)
                || Text(value, "status") is "failed" or "error" or "cancelled" or "canceled"
                || value.TryGetProperty("exit_code", out var code) && code.ValueKind == JsonValueKind.Number
                    && code.TryGetInt32(out int exitCode) && exitCode != 0;
        }
    }

    /// <summary>
    /// Até onde cada transcript já foi lido. Eles só crescem no fim; antes, cada mudança relia o arquivo inteiro
    /// (8,8 MB numa sessão longa, várias vezes por minuto), e as linhas grandes se acumulavam no heap de objetos grandes
    /// do .NET (~280 MB medidos em 09/11/2026), além de manter o disco ocupado.
    /// </summary>
    private sealed class Cursor
    {
        public readonly JsonlCursor Reader = new();
        public long Used;                        // ordem da última leitura: a menor sai quando passa de 20 conversas
        public List<ActivityStep> EarlierSteps = []; // plano das linhas que já saíram do trecho final
        public readonly LinkedList<Entry> Tail = new();
        public readonly PlanCalls Calls = new();
        public long TailChars;
        public DateTimeOffset? Started;
        public string? EarlierTurn;
        public DateTimeOffset? EarlierTurnStartedAt;
        public bool Partial;
    }

    private static readonly Dictionary<string, Cursor> Cursors = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock CursorGate = new();
    private static long _reads; // contador de leituras, sob CursorGate
    /// <summary>Bytes de conteúdo processados na última leitura, além das sondagens de identidade.</summary>
    [field: ThreadStatic]
    internal static long LastBytesRead { get; private set; }

    public static ActivityDigest Read(string? path)
    {
        LastBytesRead = 0;
        if (string.IsNullOrEmpty(path)) return Parse([], hasTranscript: false);
        lock (CursorGate)
        {
            string key = Path.GetFullPath(path);
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (!Cursors.TryGetValue(key, out var cursor) || cursor.Reader.Position?.Matches(file) == false)
                {
                    if (!Cursors.ContainsKey(key) && Cursors.Count >= 20) Cursors.Remove(Cursors.MinBy(c => c.Value.Used).Key);
                    Cursors[key] = cursor = new Cursor();
                }
                cursor.Used = ++_reads;
                LastBytesRead = cursor.Reader.Read(file, line => Add(cursor, line), () => cursor.Partial = true);
                var digest = Fold(cursor.Tail, cursor.Partial, hasTranscript: true, cursor.EarlierSteps, cursor.EarlierTurn, cursor.EarlierTurnStartedAt);
                return cursor.Started is null || digest.StartedAt <= cursor.Started ? digest : digest with { StartedAt = cursor.Started };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Cursors.Remove(key);
                return Parse([], hasTranscript: false);
            }
        }
    }

    private static void Add(Cursor cursor, ReadOnlyMemory<byte> line)
    {
        var entry = Interpret(line, Encoding.UTF8.GetCharCount(line.Span), cursor.Calls);
        if (cursor.Started is null && entry.At is not null) cursor.Started = entry.At;
        cursor.Tail.AddLast(entry); cursor.TailChars += entry.Chars;
        while ((cursor.TailChars > TailLimit || cursor.Tail.Count > 32768) && cursor.Tail.First is { } first)
        {
            cursor.Tail.RemoveFirst(); cursor.TailChars -= first.Value.Chars;
            cursor.Partial = true;
            if (first.Value.ResetPlan)
            {
                cursor.EarlierSteps.Clear();
                cursor.EarlierTurn = first.Value.TurnId;
                cursor.EarlierTurnStartedAt = first.Value.At;
            }
            if (first.Value.Plans is { } plans)
            {
                var steps = new List<ActivityStep>(cursor.EarlierSteps);
                foreach (var plan in plans) Plan(plan, steps);
                cursor.EarlierSteps = steps;
            }
        }
    }

    /// <summary>Extrai apenas mensagens públicas e planos registrados. Nunca exibe raciocínio interno ou saídas de ferramentas.</summary>
    public static ActivityDigest Parse(IEnumerable<string> lines, bool partial = false, bool hasTranscript = true, IReadOnlyList<ActivityStep>? initialSteps = null)
    {
        var calls = new PlanCalls();
        return Fold(lines.Select(line => Interpret(Encoding.UTF8.GetBytes(line), line.Length, calls)), partial, hasTranscript, initialSteps);
    }

    private static ActivityDigest Fold(IEnumerable<Entry> entries, bool partial, bool hasTranscript, IReadOnlyList<ActivityStep>? initialSteps,
        string? turn = null, DateTimeOffset? turnStartedAt = null)
    {
        string? request = null;
        var updates = new List<ActivityUpdate>();
        var steps = initialSteps is null ? new List<ActivityStep>() : new List<ActivityStep>(initialSteps);
        DateTimeOffset? started = null;
        foreach (var entry in entries)
        {
            if (entry.At is { } at && (started is null || at < started)) started = at;
            if (entry.ResetPlan)
            {
                steps.Clear();
                turn = entry.TurnId;
                turnStartedAt = entry.At;
            }
            if (entry.Plans is { } plans) foreach (var plan in plans) Plan(plan, steps);
            if (entry.Text is not { } combined) continue;
            if (entry.User)
            {
                request ??= combined;
                updates.Add(new("Pedido ou orientação do usuário: " + combined, entry.At));
            }
            else if (updates.LastOrDefault()?.Text != combined)
            {
                updates.Add(new(combined, entry.At));
            }
            if (updates.Count > 24) updates.RemoveAt(0);
        }
        return new(request, updates, steps, partial, hasTranscript) { StartedAt = started, TurnId = turn, TurnStartedAt = turnStartedAt };
    }

    private static Entry Interpret(ReadOnlyMemory<byte> utf8, int chars, PlanCalls calls)
    {
        var entry = new Entry { Chars = chars };
        try
        {
            using var doc = JsonDocument.Parse(utf8);
            Interpret(doc.RootElement, entry, calls);
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { }
        catch (JsonException) { } // arquivo sendo escrito: linha incompleta não interrompe a atualização
        return entry;
    }

    private static void Interpret(JsonElement root, Entry entry, PlanCalls calls)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        entry.At = DateTimeOffset.TryParse(Text(root, "timestamp"), out var date) ? date : null;
        if (Text(root, "type") == "event_msg" && root.TryGetProperty("payload", out var ev))
        {
            if (Text(ev, "type") is "task_started" or "turn_started")
            {
                entry.ResetPlan = true;
                calls.Clear();
                entry.TurnId = Text(ev, "turn_id") ?? Text(ev, "turnId");
            }
            if (Text(ev, "type") is "plan_update" or "plan_updated" or "turn_plan_updated") AddPlan(entry, ev, calls);
            return;
        }
        if (Text(root, "method") == "turn/plan/updated" && root.TryGetProperty("params", out var args))
        {
            AddPlan(entry, args, calls);
            return;
        }
        JsonElement message;
        if (Text(root, "type") == "response_item" && root.TryGetProperty("payload", out var payload)) message = payload;
        // Claude: somente registros da conversa ("user"/"assistant"). Cópias como "api-request-blob"
        // repetem mensagens antigas e podiam reaplicar um plano já superado.
        else if (Text(root, "type") is null or "user" or "assistant"
            && root.TryGetProperty("message", out var claude) && claude.ValueKind == JsonValueKind.Object) message = claude;
        else return;
        if (message.ValueKind != JsonValueKind.Object) return;
        string? kind = Text(message, "type"), role = Text(message, "role");
        if (kind is "function_call_output" or "custom_tool_call_output")
        {
            calls.Result(entry, Text(message, "call_id"), message, claude: false);
            return;
        }
        if (kind is "function_call" or "custom_tool_call")
        {
            string? name = Text(message, "name");
            if (IsPlanTool(name) && (message.TryGetProperty("arguments", out var input) || message.TryGetProperty("input", out input)))
                AddPlan(entry, input, calls, Text(message, "call_id"));
            else if (name is "exec" or "functions.exec" && Text(message, "input") is { } code)
                AddLiteralPlan(entry, code, calls, Text(message, "call_id"));
            return;
        }
        if (Text(message, "channel") is "analysis" or "justify" or "confidence") return;
        if (role is not ("user" or "assistant") || !message.TryGetProperty("content", out var content)) return;
        var text = new List<string>();
        if (content.ValueKind == JsonValueKind.String) text.Add(content.GetString() ?? "");
        else if (content.ValueKind == JsonValueKind.Array)
            foreach (var block in content.EnumerateArray())
            {
                string? type = Text(block, "type");
                if (type is "text" or "input_text" or "output_text")
                { if (Text(block, "text") is { } value) text.Add(value); }
                else if (role == "assistant" && type == "tool_use"
                    && Text(block, "name") is { } name && IsPlanTool(name)
                    && block.TryGetProperty("input", out var input)) AddPlan(entry, input, calls, Text(block, "id"));
                else if (role == "user" && type == "tool_result")
                    calls.Result(entry, Text(block, "tool_use_id"), block, claude: true);
            }
        string combined = Short(string.Join("\n", text), 1800);
        if (string.IsNullOrWhiteSpace(combined)) return;
        // Eventos de ambiente/instruções não são um pedido novo da pessoa.
        if (role == "user" && CodexModelBridge.IsInjectedContext(combined)) return;
        entry.Text = combined;
        entry.User = role == "user";
    }

    private static bool IsPlanTool(string? name) => name is "TodoWrite" or "write_todos" or "manage_todo_list"
        || name?.EndsWith("update_plan", StringComparison.Ordinal) == true;

    private static void AddPlan(Entry entry, JsonElement input, PlanCalls calls, string? id = null)
    {
        if (input.ValueKind == JsonValueKind.String)
        {
            using var doc = JsonDocument.Parse(input.GetString()!);
            if (doc.RootElement.ValueKind == JsonValueKind.Object) AddPlan(entry, doc.RootElement, calls, id);
        }
        else if (input.ValueKind == JsonValueKind.Object) calls.Add(entry, input, id);
    }

    // Somente o argumento literal da chamada. Nunca executar código do histórico.
    private static void AddLiteralPlan(Entry entry, string code, PlanCalls calls, string? id)
    {
        string call = code.Trim();
        if (call.StartsWith("text(", StringComparison.Ordinal)) call = call[5..].TrimStart();
        if (call.StartsWith("await ", StringComparison.Ordinal)) call = call[6..].TrimStart();
        const string prefix = "tools.update_plan(";
        if (!call.StartsWith(prefix, StringComparison.Ordinal)) return;
        var body = call[prefix.Length..].TrimEnd(' ', ';', ')');
        // Propriedades sem aspas são comuns no JavaScript. Preserve as strings do roteiro.
        body = System.Text.RegularExpressions.Regex.Replace(body,
            """("(?:\\.|[^"\\])*")|([,{]\s*)(plan|step|status|explanation)(?=\s*:)""",
            m => m.Groups[1].Success ? m.Value : m.Groups[2].Value + "\"" + m.Groups[3].Value + "\"",
            System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(100));
        using var doc = JsonDocument.Parse(body, new JsonDocumentOptions { AllowTrailingCommas = true });
        AddPlan(entry, doc.RootElement, calls, id);
    }

    private static void Plan(JsonElement input, List<ActivityStep> steps)
    {
        if (input.ValueKind != JsonValueKind.Object) return;
        foreach (string key in new[] { "plan", "todos", "items", "todoList" })
            if (input.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array)
            {
                var replacement = new List<ActivityStep>();
                foreach (var item in list.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.Object && (Text(item, "step") ?? Text(item, "content") ?? Text(item, "text") ?? Text(item, "description") ?? Text(item, "title")) is { } label && !string.IsNullOrWhiteSpace(label))
                        replacement.Add(new(Short(label, 400), Text(item, "status") switch
                        {
                            "inProgress" or "in-progress" or "in_progress" => "in_progress",
                            "completed" or "done" => "completed",
                            _ => "pending"
                        }));
                if (replacement.Count == 0 && list.GetArrayLength() > 0) return;
                steps.Clear(); steps.AddRange(replacement); return;
            }
        if (PlanTracker.OperationOf(input) is not { } operation || steps.Count == 0) return;
        string state = string.Concat(steps.Select(s => s.Status == "completed" ? 'c' : s.Status == "in_progress" ? 'i' : 'p'));
        string updated = PlanTracker.Apply(state, operation) ?? state;
        for (int i = 0; i < steps.Count; i++) steps[i] = steps[i] with { Status = updated[i] == 'c' ? "completed" : updated[i] == 'i' ? "in_progress" : "pending" };
    }

    private static string? Text(JsonElement element, string key) => element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static string Short(string text, int length) => text.Length <= length ? text.Trim() : text[..length].Trim() + "…";
}

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai.Codex;

/// <summary>
/// Renomeia sozinho os chats do ChatGPT e as conversas locais do Codex para "DD/MM/AAAA - Tema - Assunto". Usa o login do Codex (auth.json, o mesmo da
/// cota): lista as conversas recentes da conta, gera o título com o modelo mais leve da conta (endpoint do Codex, sem
/// guardar nada) e grava pelo mesmo pedido que o site faz ao renomear. Endpoints internos do ChatGPT: se mudarem, a
/// rodada falha em silêncio (só o registro) e nada é alterado.
/// </summary>
public sealed class ChatGptTitleRenamer : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private static readonly TimeSpan RequestSpacing = TimeSpan.FromSeconds(5);
    private const int RoundLimit = 5;
    private const string Api = "https://chatgpt.com/backend-api";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    private readonly Func<bool> _enabled;
    private readonly Func<bool> _blocked;
    private readonly Action<string> _log;
    private readonly HashSet<string> _done = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Count, DateTimeOffset RetryAt)> _failures = new(StringComparer.Ordinal);
    private string? _generation, _codexCursor;
    private int _chatOffset;
    private bool _automatic, _codexNext;
    private const int PageBudget = 2;
    internal Func<Auth?>? Credentials { get; init; }
    internal Func<string, JsonNode, CancellationToken, Task<JsonElement>>? Rpc { get; init; }
    internal Func<DateTimeOffset> UtcNow { get; init; } = () => DateTimeOffset.UtcNow;
    internal HttpClient Client { get; init; } = Http;
    internal TimeSpan Spacing { get; init; } = RequestSpacing;
    private readonly Dictionary<string, DateTimeOffset> _deferredReads = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _cts;
    private DateTimeOffset _nextRequestUtc;
    private int _consecutiveRateLimits;

    private sealed class RenameRateLimitedException : Exception { }
    private sealed class RoundPausedException : Exception { }
    private sealed record Candidate(string Id, string? Title, DateTimeOffset Created, DateTimeOffset? Updated, string? Preview = null);

    /// <param name="enabled">Opção ligada nas Configurações.</param>
    /// <param name="blocked">Cota do Codex esgotada: a rodada espera.</param>
    public ChatGptTitleRenamer(Func<bool> enabled, Func<bool> blocked, Action<string> log)
    { _enabled = enabled; _blocked = blocked; _log = log; }

    public int RenamedCount { get; private set; }
    public DateTimeOffset? LastRun { get; private set; }
    public DateTimeOffset RetryAtUtc { get; private set; }
    public DateTimeOffset NextRetryAtUtc { get; private set; }

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(Interval);
            while (await SafeTick(timer, ct))
            {
                if (_enabled() && !Presence.Away && !_blocked())
                    try { await RunRoundAsync(automatic: true, ct); } catch (OperationCanceledException) { return; } catch (Exception ex) { _log("Títulos do ChatGPT: " + ex.Message); }
            }
        }, ct);
    }

    private static async Task<bool> SafeTick(PeriodicTimer t, CancellationToken ct) { try { return await t.WaitForNextTickAsync(ct); } catch { return false; } }

    public void Stop() { try { _cts?.Cancel(); } catch { } _cts = null; }
    public void Dispose() => Stop();

    /// <summary>Processa até cinco conversas por rodada, compartilhadas entre ChatGPT e Codex.</summary>
    public Task<int> RunOnceAsync(CancellationToken ct = default) => RunRoundAsync(automatic: false, ct);

    private bool Paused => _blocked() || (_automatic && (!_enabled() || Presence.Away));

    private void Guard(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Paused) throw new RoundPausedException();
    }

    internal async Task<int> RunRoundAsync(bool automatic, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _automatic = automatic;
            if (Paused || UtcNow() < RetryAtUtc || ReadAuth() is not { } auth) return 0;
            string generation = Generation(auth);
            if (_generation != generation)
            {
                _generation = generation;
                _done.Clear();
                _failures.Clear();
                _deferredReads.Clear();
                _chatOffset = 0;
                _codexCursor = null;
            }
            LastRun = UtcNow().ToLocalTime();
            int initialCount = RenamedCount;
            try
            {
                await RenameBatchAsync(auth, ct);
                _consecutiveRateLimits = 0;
            }
            catch (RoundPausedException)
            {
                _log("Títulos: rodada suspensa após mudança da configuração, da conta ou da cota.");
            }
            catch (RenameRateLimitedException)
            {
                _log($"Títulos do ChatGPT: rodada interrompida por HTTP 429. Próxima tentativa a partir de {RetryAtUtc.ToLocalTime():g}.");
            }
            return RenamedCount - initialCount;
        }
        finally
        {
            var now = UtcNow();
            NextRetryAtUtc = RetryAtUtc > now ? RetryAtUtc
                : _failures.Values.Select(x => x.RetryAt).Where(t => t > now).DefaultIfEmpty().Min();
            _gate.Release();
        }
    }

    private static string Generation(Auth auth)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{auth.Account}\n{auth.Token}\n{auth.Model}")));

    private void GuardAccount(CancellationToken ct)
    {
        if (ReadAuth() is not { } current || Generation(current) != _generation) throw new RoundPausedException();
        Guard(ct);
    }

    private bool Waiting(string key) => _done.Contains(key) || _failures.GetValueOrDefault(key).RetryAt > UtcNow()
        || _deferredReads.GetValueOrDefault(key) > UtcNow();

    private void Retry(string key)
    {
        int failures = Math.Min(6, _failures.GetValueOrDefault(key).Count + 1);
        var retryAt = UtcNow().AddMinutes(5 * (1 << (failures - 1)));
        _failures[key] = (failures, retryAt);
        _log($"Títulos: falha na conversa. Nova tentativa permitida a partir de {retryAt.ToLocalTime():g}.");
    }

    private async Task RenameBatchAsync(Auth auth, CancellationToken ct)
    {
        var chat = await ListChatGptAsync(auth, ct);
        var codex = new Queue<Candidate>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        CodexComposerConnection? connection = null;
        var call = Rpc;
        try
        {
            Guard(ct);
            try
            {
                if (call is null && CodexAppServerClient.FindCodexExecutable() is not null)
                {
                    connection = await CodexComposerConnection.OpenAsync(timeout.Token);
                    call = connection.CallAsync;
                }
                if (call is not null) await ListCodexAsync(codex, call, timeout.Token);
            }
            catch (Exception ex) when (ex is not RoundPausedException && !ct.IsCancellationRequested)
            {
                _codexCursor = null;
                _log("Títulos do Codex: " + ex.Message);
            }
            // Alterna a fonte inclusive entre rodadas ímpares. Se uma fila acabar, a outra usa o saldo.
            for (int spent = 0; spent < RoundLimit && (chat.Count > 0 || codex.Count > 0); spent++)
            {
                Guard(ct);
                bool local = codex.Count > 0 && (_codexNext || chat.Count == 0);
                _codexNext = !local;
                var candidate = (local ? codex : chat).Dequeue();
                string key = local ? "codex:" + candidate.Id : candidate.Id;
                if (Waiting(key)) continue;
                try
                {
                    if (local) await RenameCodexAsync(auth, candidate, call!, timeout.Token);
                    else await RenameChatGptAsync(auth, candidate, ct);
                }
                catch (Exception ex) when (ex is not (RoundPausedException or RenameRateLimitedException) && !ct.IsCancellationRequested)
                {
                    Retry(key);
                    _log("Títulos: " + ex.Message);
                }
            }
        }
        finally { if (connection is not null) await connection.DisposeAsync(); }
    }

    private async Task<Queue<Candidate>> ListChatGptAsync(Auth auth, CancellationToken ct)
    {
        var pending = new Queue<Candidate>();
        for (int page = 0; page < PageBudget; page++)
        {
            using var list = await SendAsync(auth, HttpMethod.Get, $"{Api}/conversations?offset={_chatOffset}&limit=100&order=updated", null, ct);
            if (list is null || !list.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            { _chatOffset = 0; break; }
            foreach (var item in items.EnumerateArray())
            {
                string? id = Str(item, "id"), title = Str(item, "title");
                if (string.IsNullOrEmpty(id) || Waiting(id)) continue;
                var created = Time(item, "create_time");
                if (ShouldRename(title, created, UtcNow()))
                    pending.Enqueue(new(id, title, created!.Value, Time(item, "update_time")));
            }
            if (pending.Count >= RoundLimit) break;
            _chatOffset += items.GetArrayLength();
            if (items.GetArrayLength() < 100 || _chatOffset >= 5000) { _chatOffset = 0; break; }
        }
        return pending;
    }

    private async Task ListCodexAsync(Queue<Candidate> pending, Func<string, JsonNode, CancellationToken, Task<JsonElement>> call, CancellationToken ct)
    {
        for (int page = 0; page < PageBudget; page++)
        {
            Guard(ct);
            var request = new JsonObject { ["archived"] = false, ["sortKey"] = "updated_at", ["limit"] = 50 };
            if (_codexCursor is not null) request["cursor"] = _codexCursor;
            var result = await call("thread/list", request, ct);
            if (!result.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) { _codexCursor = null; break; }
            foreach (var item in data.EnumerateArray())
            {
                var info = CodexThreadInfo.FromThreadList(item);
                if (info.Id.Length == 0 || Waiting("codex:" + info.Id) || !CodexQuotaStops.IsUserThread(info)) continue;
                var created = Time(item, "createdAt");
                if (!ShouldRename(info.Title, created, UtcNow())) continue;
                string preview = Str(item, "preview") ?? "";
                if (preview.Trim().Length + (info.Title?.Length ?? 0) >= 2)
                    pending.Enqueue(new(info.Id, info.Title, created!.Value, info.UpdatedAt, preview.Length > 3000 ? preview[..3000] : preview));
            }
            if (pending.Count >= RoundLimit) break;
            _codexCursor = Str(result, "nextCursor");
            if (string.IsNullOrEmpty(_codexCursor)) { _codexCursor = null; break; }
        }
    }

    private static bool SameChat(JsonElement current, Candidate candidate)
        => current.ValueKind == JsonValueKind.Object && (Str(current, "conversation_id") ?? Str(current, "id")) == candidate.Id
            && current.TryGetProperty("title", out var title) && title.ValueKind is JsonValueKind.Null or JsonValueKind.String
            && Str(current, "title") == candidate.Title
            && (candidate.Updated is null || Time(current, "update_time")?.ToUnixTimeMilliseconds() == candidate.Updated.Value.ToUnixTimeMilliseconds());

    private async Task RenameChatGptAsync(Auth auth, Candidate candidate, CancellationToken ct)
    {
        string id = candidate.Id, url = $"{Api}/conversation/{Uri.EscapeDataString(id)}";
        using var conv = await SendAsync(auth, HttpMethod.Get, url, null, ct);
        if (conv is null) { Retry(id); return; }
        if (!SameChat(conv.RootElement, candidate)) return;
        string excerpt = Excerpt(conv.RootElement);
        if (excerpt.Length < 20) { _deferredReads[id] = UtcNow().AddDays(1); return; }
        string? subject = await GenerateAsync(auth, excerpt, ct);
        if (subject is null) { Retry(id); return; }
        string newTitle = Compose(candidate.Created, subject);

        EntityTagHeaderValue? tag = null;
        using var fresh = await SendAsync(auth, HttpMethod.Get, url, null, ct, onTag: value => tag = value);
        if (fresh is null) { Retry(id); return; }
        var expected = candidate with { Updated = Time(conv.RootElement, "update_time") };
        if (!SameChat(fresh.RootElement, expected)
            || Str(fresh.RootElement, "current_node") != Str(conv.RootElement, "current_node")) return;
        using var ok = await SendAsync(auth, HttpMethod.Patch, url, new JsonObject { ["title"] = newTitle }.ToJsonString(), ct, condition: tag);
        if (ok is null) { Retry(id); return; }
        _done.Add(id);
        _failures.Remove(id);
        RenamedCount++;
        _log($"Títulos do ChatGPT: «{candidate.Title}» → «{newTitle}»");
    }

    private async Task RenameCodexAsync(Auth auth, Candidate candidate, Func<string, JsonNode, CancellationToken, Task<JsonElement>> call, CancellationToken ct)
    {
        string id = candidate.Id, key = "codex:" + id;
        string prompt = (candidate.Title is { Length: > 0 } ? "título atual: " + candidate.Title + "\n" : "") + "user: " + candidate.Preview;
        string? subject = await GenerateAsync(auth, prompt, ct);
        if (subject is null) { Retry(key); return; }
        GuardAccount(ct);
        var fresh = await call("thread/read", new JsonObject { ["threadId"] = id, ["includeTurns"] = false }, ct);
        if (!fresh.TryGetProperty("thread", out var thread) || !thread.TryGetProperty("name", out _)) return;
        var info = CodexThreadInfo.FromThreadList(thread);
        if (info.Id != id || info.Title != candidate.Title || info.UpdatedAt != candidate.Updated) return;
        string newTitle = Compose(candidate.Created, subject);
        GuardAccount(ct);
        await call("thread/name/set", new JsonObject { ["threadId"] = id, ["name"] = newTitle }, ct);
        _done.Add(key);
        _failures.Remove(key);
        RenamedCount++;
        _log($"Títulos do Codex: «{candidate.Title}» → «{newTitle}»");
    }

    // ------------------------------------------------------------------ regras (testadas)

    private static readonly Regex Formatted = new(@"^\d{2}/\d{2}/\d{4} - .+ - .+", RegexOptions.Compiled);

    public static bool IsFormatted(string? title) => title is not null && Formatted.IsMatch(title.Trim());

    /// <summary>
    /// Fora do formato e com pelo menos 3 minutos (o ChatGPT dá o título dele logo depois da primeira resposta; antes
    /// disso, o nosso seria trocado). Qualquer idade: as antigas também entram.
    /// </summary>
    public static bool ShouldRename(string? title, DateTimeOffset? created, DateTimeOffset now) =>
        !IsFormatted(title) && created is { } c && now - c >= TimeSpan.FromMinutes(3);

    public static string Compose(DateTimeOffset createdUtc, string subject) =>
        createdUtc.ToLocalTime().ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) + " - " + subject;

    /// <summary>Limpa a resposta do modelo: uma linha, sem aspas nem data, até 80 caracteres; null se não vier "Tema - Assunto".</summary>
    public static string? CleanSubject(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim().Split('\n')[0].Trim().Trim('"', '\'', '«', '»', '“', '”', '*', ' ', '.');
        s = Regex.Replace(s, @"^(t[íi]tulo:\s*)", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"^\d{2}/\d{2}/\d{4}\s*-\s*", "");
        s = Regex.Replace(s, @"\s*[–—]\s*", " - ");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        if (s.Length > 80) s = s[..80].TrimEnd(' ', '-');
        return s.Contains(" - ", StringComparison.Ordinal) && s.Length >= 5 ? s : null;
    }

    /// <summary>Início da conversa (até 4 mensagens de texto, 3000 caracteres) a partir do JSON de /conversation/{id}.</summary>
    public static string Excerpt(JsonElement conv)
    {
        if (conv.ValueKind != JsonValueKind.Object || !conv.TryGetProperty("mapping", out var mapping)
            || mapping.ValueKind != JsonValueKind.Object) return "";
        var nodes = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        bool linked = false;
        foreach (var item in mapping.EnumerateObject())
        {
            if (item.Value.ValueKind != JsonValueKind.Object || !nodes.TryAdd(item.Name, item.Value)) return "";
            linked |= item.Value.TryGetProperty("parent", out _) || item.Value.TryGetProperty("children", out _);
        }
        IEnumerable<JsonElement> ordered;
        if (Str(conv, "current_node") is { Length: > 0 } current)
        {
            var lineage = new Stack<JsonElement>();
            while (true)
            {
                // Remover a cada passo detecta ciclos e pais ausentes sem visitar irmãos.
                if (!nodes.Remove(current, out var node) || !node.TryGetProperty("parent", out var parent)) return "";
                lineage.Push(node);
                if (parent.ValueKind == JsonValueKind.Null) break;
                if (parent.ValueKind != JsonValueKind.String || parent.GetString() is not { Length: > 0 } id) return "";
                current = id;
            }
            ordered = lineage;
        }
        else
        {
            // Compatibilidade com registros antigos, sem metadados de árvore.
            if (linked || conv.TryGetProperty("current_node", out _)) return "";
            ordered = nodes.Values.OrderBy(n => n.TryGetProperty("message", out var m) ? Time(m, "create_time") : null);
        }
        var lines = new List<string>();
        foreach (var node in ordered)
        {
            if (!node.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.Object) continue;
            string? role = m.TryGetProperty("author", out var a) ? Str(a, "role") : null;
            if (role is not ("user" or "assistant") || Str(m, "recipient") is not (null or "all")
                || Str(m, "channel") is "analysis" or "commentary") continue;
            if (m.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object
                && meta.TryGetProperty("is_visually_hidden_from_conversation", out var hidden) && hidden.ValueKind == JsonValueKind.True) continue;
            if (!m.TryGetProperty("content", out var c) || c.ValueKind != JsonValueKind.Object
                || !c.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array) continue;
            string text = string.Join(" ", parts.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString())).Trim();
            if (text.Length == 0) continue;
            lines.Add(role + ": " + text);
            if (lines.Count == 4) break;
        }
        string all = string.Join("\n", lines);
        return all.Length > 3000 ? all[..3000] : all;
    }

    /// <summary>Modelo mais leve da conta (models_cache.json do Codex): "luna"/"mini"; senão, o do config.toml.</summary>
    public static string? PickModel(string? modelsCacheJson, string? configToml)
    {
        try
        {
            if (modelsCacheJson is not null && JsonNode.Parse(modelsCacheJson)?["models"] is JsonArray arr)
            {
                var slugs = arr.Select(m => m?["slug"]?.GetValue<string>()).OfType<string>().ToList();
                if (slugs.FirstOrDefault(s => s.EndsWith("-luna", StringComparison.Ordinal)) is { } luna) return luna;
                if (slugs.FirstOrDefault(s => s.Contains("mini", StringComparison.Ordinal)) is { } mini) return mini;
            }
        }
        catch { }
        return configToml is null ? null
            : Regex.Match(configToml.Split("\n[", 2)[0], @"(?m)^\s*model\s*=\s*""([^""]+)""") is { Success: true } m ? m.Groups[1].Value : null;
    }

    // ------------------------------------------------------------------ rede

    internal sealed record Auth(string Token, string? Account, string? Model);

    private Auth? ReadAuth()
    {
        if (Credentials is not null) return Credentials();
        try
        {
            string home = CodexAppServerClient.CodexHome();
            var root = JsonNode.Parse(File.ReadAllText(Path.Combine(home, "auth.json")));
            string? token = root?["tokens"]?["access_token"]?.GetValue<string>();
            if (string.IsNullOrEmpty(token)) return null;
            string? account = root?["tokens"]?["account_id"]?.GetValue<string>();
            string Read(string f) { try { return File.ReadAllText(Path.Combine(home, f)); } catch { return null!; } }
            return new Auth(token, account, PickModel(Read("models_cache.json"), Read("config.toml")));
        }
        catch { return null; }
    }

    internal static DateTimeOffset RateLimitRetryAt(DateTimeOffset now, RetryConditionHeaderValue? retryAfter, int consecutiveRateLimits)
    {
        var serverDeadline = retryAfter?.Date ?? now + (retryAfter?.Delta ?? TimeSpan.Zero);
        var fallbackDeadline = now + TimeSpan.FromHours(1 << Math.Clamp(consecutiveRateLimits - 1, 0, 2));
        return serverDeadline > fallbackDeadline ? serverDeadline : fallbackDeadline;
    }

    private async Task<HttpResponseMessage> SendPacedAsync(HttpRequestMessage request, HttpCompletionOption completion, CancellationToken ct)
    {
        Guard(ct);
        var delay = _nextRequestUtc - UtcNow();
        if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
        if (request.Method == HttpMethod.Get) Guard(ct);
        else GuardAccount(ct);
        _nextRequestUtc = UtcNow() + Spacing;
        var response = await Client.SendAsync(request, completion, ct);
        if (response.StatusCode != HttpStatusCode.TooManyRequests) return response;

        using (response)
            RetryAtUtc = RateLimitRetryAt(UtcNow(), response.Headers.RetryAfter, ++_consecutiveRateLimits);
        throw new RenameRateLimitedException();
    }

    private async Task<JsonDocument?> SendAsync(Auth auth, HttpMethod method, string url, string? json, CancellationToken ct,
        Action<EntityTagHeaderValue?>? onTag = null, EntityTagHeaderValue? condition = null)
    {
        using var req = Request(auth, method, url, json);
        if (condition is { IsWeak: false }) req.Headers.IfMatch.Add(condition);
        using var resp = await SendPacedAsync(req, HttpCompletionOption.ResponseContentRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            _log($"Títulos do ChatGPT: {method} {new Uri(url).AbsolutePath} → HTTP {(int)resp.StatusCode}"
                + (resp.StatusCode == HttpStatusCode.Unauthorized ? " (login do Codex expirado; abra o Codex para renovar)" : ""));
            return null;
        }
        onTag?.Invoke(resp.Headers.ETag);
        string text = await resp.Content.ReadAsStringAsync(ct);
        try { return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text); } catch { return JsonDocument.Parse("{}"); }
    }

    private static HttpRequestMessage Request(Auth auth, HttpMethod method, string url, string? json)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        if (auth.Account is { } acc) req.Headers.TryAddWithoutValidation("chatgpt-account-id", acc);
        req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 WinStatusBar");
        if (json is not null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return req;
    }

    private const string Instructions =
        "Gere um título curto para a conversa no formato 'Tema - Assunto' (em português, sem data, sem aspas, até 60 caracteres). Responda só o título.";

    private async Task<string?> GenerateAsync(Auth auth, string excerpt, CancellationToken ct)
    {
        if (auth.Model is null) { _log("Títulos do ChatGPT: nenhum modelo do Codex encontrado."); return null; }
        var body = new JsonObject
        {
            ["model"] = auth.Model, ["instructions"] = Instructions, ["stream"] = true, ["store"] = false,
            ["input"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "input_text", ["text"] = excerpt }),
            }),
        };
        using var req = Request(auth, HttpMethod.Post, $"{Api}/codex/responses", body.ToJsonString());
        using var resp = await SendPacedAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode) { _log($"Títulos do ChatGPT: título com {auth.Model} → HTTP {(int)resp.StatusCode}"); return null; }
        var sb = new StringBuilder();
        using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync(ct));
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (!line.StartsWith("data: ", StringComparison.Ordinal) || !line.Contains("output_text.delta", StringComparison.Ordinal)) continue;
            try { using var d = JsonDocument.Parse(line[6..]); if (Str(d.RootElement, "delta") is { } delta) sb.Append(delta); } catch { }
        }
        if (CleanSubject(sb.ToString()) is { } subject) return subject;
        // Resposta sem "Tema - Assunto" (às vezes vem só o assunto): vira "Conversa - <resposta>".
        string? fallback = CleanSubject("Conversa - " + sb.ToString().Trim().Split('\n')[0]);
        if (fallback is null) _log($"Títulos: resposta do modelo sem título utilizável («{(sb.Length > 60 ? sb.ToString()[..60] : sb.ToString())}»)");
        return fallback;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static DateTimeOffset? Time(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number)
        {
            double n = v.GetDouble(); // segundos (ChatGPT, Codex) ou milissegundos
            return DateTimeOffset.FromUnixTimeMilliseconds((long)(n > 1e11 ? n : n * 1000));
        }
        return v.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
    }
}

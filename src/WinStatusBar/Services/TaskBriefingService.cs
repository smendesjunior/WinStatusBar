using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinStatusBar.Core.Ai;

namespace WinStatusBar.Services;

/// <summary>
/// Etapas da sessão selecionada para o acompanhamento. Prioridade: o plano registrado pela própria IA
/// (TodoWrite / update_plan, lido do transcript local). Sem plano registrado, uma chamada efêmera e leve
/// deduz o roteiro a partir da conversa (marcado como deduzido). O resumo em texto foi removido em 07/11/2026.
/// </summary>
internal sealed class TaskBriefingService : IDisposable
{
    public sealed record Briefing(string Session, string Text, string Status, DateTimeOffset? UpdatedAt)
    {
        public IReadOnlyList<ActivityStep> Steps { get; init; } = [];
        /// <summary>Etapas deduzidas por IA (a sessão não registrou um plano).</summary>
        public bool Inferred { get; init; }
        /// <summary>Início da conversa lido do transcript (vale também depois de a barra reiniciar).</summary>
        public DateTimeOffset? StartedAt { get; init; }
    }
    private sealed class Entry
    {
        public string? Path;
        public long Length;
        public DateTime WriteTime;
        public ActivityDigest? Digest;
        public DateTimeOffset? UpdatedAt;
        public IReadOnlyList<ActivityStep> Inferred = [];
        public string Fingerprint = "";
        public DateTimeOffset Attempt;
        public DateTimeOffset LastChange = DateTimeOffset.UtcNow;
        public int Calls;
        public bool Loaded;
    }
    private sealed record Saved(List<ActivityStep> Steps, string Fingerprint, DateTimeOffset? UpdatedAt, int Calls = 0, string? Turn = null);
    private static string CacheFile(string id) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WinStatusBar", "TaskBriefings", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))) + ".plan.json");
    private readonly Func<AgentSession?> _session;
    private readonly Func<bool> _enabled;
    private readonly Func<int> _interval;
    private readonly CancellationTokenSource _stop = new();
    // Até 20 conversas; ao encher, sai a que está há mais tempo sem acompanhamento (não a recém-selecionada).
    private readonly WinStatusBar.Core.RecentCache<string, Entry> _cache = new(20);
    private int _started;
    private Briefing _currentValue = new("", "", "Aguardando uma tarefa selecionada.", null);
    private string _currentKey = "";
    public Briefing Current => _currentValue;
    /// <summary>Etapas/estado mudaram: a barra recalcula o donut na hora, em vez de esperar o próximo ciclo de 5 s.</summary>
    public event EventHandler? Changed;
    /// <summary>Verdadeiro para sessões cuja dedução por IA deve ficar parada (ex.: Codex com a cota bloqueada).</summary>
    public Func<AgentSession, bool>? SkipInference { get; set; }
    /// <summary>Pastas das conversas conhecidas, para achar uma análise do Editor de Relatórios em andamento (<see cref="ReportAnalysisLock"/>).</summary>
    public Func<IEnumerable<string?>>? KnownFolders { get; set; }
    // A15: última dedução de qualquer conversa (intervalo global) e a conferência da trava da análise do Editor, guardada por 30 s.
    private DateTimeOffset _lastAnyAttempt, _lockChecked;
    private bool _analysisRunning;

    private bool ReportAnalysisRunning(AgentSession session)
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _lockChecked < TimeSpan.FromSeconds(30)) return _analysisRunning;
        _lockChecked = now;
        bool running = false;
        try { running = ReportAnalysisLock.FindAlive((KnownFolders?.Invoke() ?? []).Prepend(session.ProjectDir)) is not null; }
        catch (Exception ex) { App.Log("Acompanhamento: trava da análise do Editor de Relatórios: " + ex.Message); }
        if (running != _analysisRunning)
            App.Log(running ? "Acompanhamento: análise do Editor de Relatórios em andamento; a dedução do roteiro fica parada." : "Acompanhamento: análise do Editor de Relatórios encerrada; a dedução do roteiro volta.");
        return _analysisRunning = running;
    }
    private Briefing _current
    {
        get => _currentValue;
        set
        {
            _currentValue = value;
            string key = value.Session + "|" + value.Inferred + "|" + string.Join(";", value.Steps.Select(s => s.Status + ":" + s.Text));
            if (key == _currentKey) return;
            _currentKey = key;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <param name="enabled">Permite deduzir o roteiro por IA quando não há plano registrado.</param>
    /// <param name="interval">Intervalo mínimo, em segundos, entre deduções por IA da mesma sessão.</param>
    public TaskBriefingService(Func<AgentSession?> session, Func<bool> enabled, Func<int> interval)
    { _session = session; _enabled = enabled; _interval = interval; }

    /// <summary>
    /// Deduz o roteiro com a mesma IA que executa a tarefa (Claude ou Codex), no modelo mais simples e no menor
    /// esforço disponíveis, numa chamada efêmera que não entra no histórico da conversa.
    /// </summary>
    private static async Task<IReadOnlyList<ActivityStep>> InferAsync(AgentSession session, string prompt, CancellationToken ct)
    {
        var target = session.Kind == AgentKind.Claude ? AgentPrompt.Target.Claude : AgentPrompt.Target.Codex;
        // Login do Claude Code vencido: não chama o CLI (a renovação concorrente apagava o login do PC).
        if (target == AgentPrompt.Target.Claude && WinStatusBar.Core.Ai.Claude.ClaudeCredentials.NeedsRefresh()) return [];
        var catalog = await AgentPrompt.CatalogAsync(target, null, ct);
        var (model, effort) = InferredPlan.SimplestModel(catalog, target == AgentPrompt.Target.Codex ? CodexDescriptions() : null);
        var result = await AgentPrompt.RunAsync(target, prompt, model, effort, null,
            new AgentPrompt.Options([], false, false, null, [], Ephemeral: true)
            { BaseInstructions = target == AgentPrompt.Target.Codex ? InferredPlan.BaseInstructions : null }, _ => { }, ct);
        App.Log($"Acompanhamento: roteiro por {model ?? "padrão"} ({effort ?? "-"})");
        if (result.Error is not null) App.Log($"Acompanhamento: roteiro por {model ?? "padrão"} falhou: {result.Error}");
        return result.Error is null ? InferredPlan.Parse(StripThinking(result.Text)) : [];
    }

    /// <summary>Descrições do catálogo do Codex ("Fast and affordable…"), para achar o modelo mais leve sem nome fixo.</summary>
    private static IReadOnlyDictionary<string, string> CodexDescriptions()
    {
        var map = new Dictionary<string, string>();
        try
        {
            string home = Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } h ? h
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            string file = Path.Combine(home, "models_cache.json");
            if (!File.Exists(file)) return map;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
                foreach (var m in models.EnumerateArray())
                    if (m.TryGetProperty("slug", out var s) && s.GetString() is { } slug
                        && m.TryGetProperty("description", out var d) && d.GetString() is { } desc) map[slug] = desc;
        }
        catch (Exception ex) { App.Log("Acompanhamento: catálogo do Codex: " + ex.Message); }
        return map;
    }

    private static string StripThinking(string text) => System.Text.RegularExpressions.Regex.Replace(text ?? "", @"(?s)<think>.*?</think>", string.Empty);

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        _ = Task.Run(Loop);
    }

    private async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            // Tela apagada ou sessão bloqueada: o acompanhamento espera; ao acender, lê só o que a conversa acrescentou.
            try { await WinStatusBar.Core.Presence.WhenVisibleAsync(_stop.Token); } catch (OperationCanceledException) { return; }
            try { await Refresh(); }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception ex) { App.Log("Acompanhamento da tarefa: " + ex.Message); }
            try { await Task.Delay(1000, _stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    private Task<IReadOnlyList<ActivityStep>>? _pending;
    private CancellationTokenSource? _timeout;
    private string? _pendingId;
    private string? _pendingFingerprint, _pendingTurn;

    private async Task Refresh()
    {
        var session = _session()?.Clone();
        if (session is null) { _timeout?.Cancel(); _current = new("", "", "Nenhuma tarefa selecionada.", null); return; }
        string id = session.Kind + ":" + session.Id;
        if (_pendingId != id || _pendingTurn != session.TurnId) _timeout?.Cancel();
        if (_pending is { IsCompleted: true } && _timeout is { IsCancellationRequested: true })
        {
            _timeout.Dispose();
            _timeout = null;
            _pending = null;
        }
        if (session.Kind == AgentKind.Api)
        {
            var tasks = session.TaskFile is { } path && File.Exists(path)
                ? TaskChecklist.Parse(File.ReadAllText(path)) : [];
            _current = tasks.Count > 0 ? new(id, "", "Lista de tarefas do Antigravity · task.md", DateTimeOffset.Now) { Steps = tasks }
                : session.ResponseSteps.Count > 0 ? new(id, "", "Lista de tarefas na resposta da IA", DateTimeOffset.Now) { Steps = session.ResponseSteps }
                : new(id, "", "Aguardando uma lista de tarefas da IA.", null);
            return;
        }
        var entry = _cache.GetOrAdd(id + ":" + session.TurnId, () => new Entry());
        if (!entry.Loaded)
        {
            entry.Loaded = true;
            try
            {
                if (File.Exists(CacheFile(id)) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(CacheFile(id))) is { } saved && saved.Turn == session.TurnId)
                { entry.Inferred = saved.Steps; entry.Fingerprint = saved.Fingerprint; entry.UpdatedAt = saved.UpdatedAt; entry.Calls = saved.Calls; }
            }
            catch (Exception ex) { App.Log("Cache de acompanhamento: " + ex.Message); }
        }
        var fileInfo = string.IsNullOrEmpty(session.TranscriptPath) ? null : new FileInfo(session.TranscriptPath);
        bool fileChanged = fileInfo is { Exists: true } && (entry.Path != fileInfo.FullName
            || entry.Length != fileInfo.Length || entry.WriteTime != fileInfo.LastWriteTimeUtc);
        // Leitura local e barata: acompanha cada mudança do arquivo (antes ficava presa ao intervalo do resumo por IA).
        if (entry.Digest is null || fileChanged || (fileInfo?.Exists != true && entry.Path != null))
        {
            entry.Digest = ActivityDigest.Read(session.TranscriptPath);
            entry.Path = fileInfo?.Exists == true ? fileInfo.FullName : null;
            entry.Length = fileInfo is { Exists: true } ? fileInfo.Length : 0;
            entry.WriteTime = fileInfo is { Exists: true } ? fileInfo.LastWriteTimeUtc : default;
            entry.LastChange = DateTimeOffset.UtcNow;
        }
        var digest = entry.Digest;
        if (!digest.HasTranscript)
        {
            _current = new(id, "", "Esta sessão informa somente o estado de atividade, sem as etapas.", null);
            return;
        }
        if (digest.Steps.Count > 0)
        {
            _timeout?.Cancel();
            entry.Inferred = [];
            _current = new(id, "", session.Kind == AgentKind.Codex ? "Roteiro do Codex · update_plan" : "Etapas registradas pela IA", DateTimeOffset.Now) { Steps = digest.Steps, StartedAt = digest.StartedAt };
            return;
        }

        // Sem plano registrado: a IA deduz o roteiro a partir da conversa.
        var source = new StringBuilder();
        source.AppendLine("Tarefa: " + session.DisplayTitle).AppendLine("Estado atual: " + session.State.ToPt())
            .AppendLine("Atividade atual: " + session.Caption).AppendLine("Pedido: " + digest.Request);
        foreach (var update in digest.Updates) source.AppendLine(update.Text);
        string evidence = source.ToString();
        if (evidence.Length > 24000) evidence = evidence[..4000] + "\n[trecho intermediário omitido]\n" + evidence[^20000..];
        string fingerprint = "plan-v1:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(evidence)));
        bool changed = fingerprint != entry.Fingerprint;
        bool allowed = _enabled();
        // Codex sem cota: a dedução falharia a cada 20-30 s abrindo processos à toa; fica parada até a cota voltar.
        bool paused = allowed && SkipInference?.Invoke(session) == true;
        string waiting = !allowed ? "A IA não registrou etapas. A dedução automática está desativada nas configurações."
            : entry.Inferred.Count > 0 ? "Roteiro deduzido pela IA a partir da conversa"
            : paused ? Localization.T("A IA não registrou etapas; a dedução fica parada enquanto a cota do Codex estiver esgotada.")
            : "A IA não registrou etapas; montando o roteiro…";
        _current = new(id, "", waiting, entry.UpdatedAt) { Steps = entry.Inferred, Inferred = entry.Inferred.Count > 0, StartedAt = digest.StartedAt };
        // A dedução pode demorar minutos. Continue lendo o roteiro nativo a cada segundo.
        if (_pending is { } pending)
        {
            if (!pending.IsCompleted) return;
            _pending = null;
            bool discard = !allowed || paused || _pendingId != id || _timeout!.IsCancellationRequested;
            _timeout!.Dispose();
            _timeout = null;
            var result = await pending;
            if (!discard) SaveInference(entry, id, _pendingFingerprint!, result, digest);
            return;
        }
        // Modo econômico: primeira dedução logo; depois, só com a conversa parada, 5 min entre chamadas e até 12 por conversa.
        if (!allowed || paused || !InferredPlan.ShouldInfer(DateTimeOffset.UtcNow, changed, entry.Inferred.Count > 0, entry.Calls,
                entry.Attempt, entry.LastChange, session.State.IsActive(), _interval())) return;
        // A15: no máximo uma dedução a cada 10 min somando todas as conversas, e nenhuma durante uma análise do Editor de Relatórios.
        if (!InferredPlan.GlobalGapElapsed(DateTimeOffset.UtcNow, _lastAnyAttempt, _interval())) return;
        if (ReportAnalysisRunning(session))
        {
            if (entry.Inferred.Count == 0)
                _current = new(id, "", "A IA não registrou etapas; a dedução fica parada enquanto houver análise do Editor de Relatórios em andamento.", entry.UpdatedAt) { StartedAt = digest.StartedAt };
            return;
        }
        entry.Attempt = _lastAnyAttempt = DateTimeOffset.UtcNow;
        entry.Calls++;
        _timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _timeout.CancelAfter(TimeSpan.FromSeconds(180));
        _pendingId = id;
        _pendingTurn = session.TurnId;
        _pendingFingerprint = fingerprint;
        _pending = RunInferenceAsync(session, InferredPlan.Prompt(evidence, digest.Partial, entry.Inferred), _timeout.Token);
    }

    // A sessão pode mudar e nunca mais consumir o resultado. Observe as falhas mesmo nesse caso.
    private static async Task<IReadOnlyList<ActivityStep>> RunInferenceAsync(AgentSession session, string prompt, CancellationToken token)
    {
        try { return await InferAsync(session, prompt, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return []; }
        catch (Exception ex) { App.Log("Dedução do roteiro: " + ex.Message); return []; }
    }

    private void SaveInference(Entry entry, string id, string fingerprint, IReadOnlyList<ActivityStep> steps, ActivityDigest digest)
    {
        if (steps.Count == 0)
        {
            if (entry.Inferred.Count == 0)
                _current = new(id, "", "A IA não registrou etapas e não foi possível montar o roteiro agora. Nova tentativa em breve.", entry.UpdatedAt) { StartedAt = digest.StartedAt };
            return;
        }
        entry.Inferred = steps;
        entry.Fingerprint = fingerprint;
        entry.UpdatedAt = DateTimeOffset.Now;
        try
        {
            string file = CacheFile(id);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(new Saved(steps.ToList(), fingerprint, entry.UpdatedAt, entry.Calls, _pendingTurn)));
            File.Move(file + ".tmp", file, true);
        }
        catch (Exception ex) { App.Log("Salvar acompanhamento: " + ex.Message); }
        if (_session() is { } selected && selected.Kind + ":" + selected.Id == id)
            _current = new(id, "", "Roteiro deduzido pela IA a partir da conversa", entry.UpdatedAt) { Steps = steps, Inferred = true, StartedAt = digest.StartedAt };
    }

    public void Dispose() => _stop.Cancel();
}

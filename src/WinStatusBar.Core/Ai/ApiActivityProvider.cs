namespace WinStatusBar.Core.Ai;

/// <summary>Tracks only requests made by this app, never infers external account activity.</summary>
public sealed class ApiActivityProvider : IAgentActivityProvider
{
    private readonly object _gate = new();
    private readonly Dictionary<string, AgentSession> _sessions = new();
    public AgentKind Kind => AgentKind.Api;
    public event EventHandler? SessionsChanged;
    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;
    public IReadOnlyList<AgentSession> Sessions
    {
        get
        {
            lock (_gate)
            {
                Expire(Now());
                return _sessions.Values.Select(s => s.Clone()).ToList();
            }
        }
    }

    private void Expire(DateTimeOffset now)
    {
        foreach (var old in _sessions.Where(x => !x.Value.State.IsActive() && now - x.Value.LastActivity > TimeSpan.FromHours(12))
            .Select(x => x.Key).ToList()) _sessions.Remove(old);
    }

    // Chat e Ações compartilham os mesmos provedores. Codex, Claude e IA local já têm monitores próprios.
    public string? BeginRequest(string conversation, AgentPrompt.Target target, string? model, string? apiProvider, string apiName, bool action = false)
        => target switch
        {
            AgentPrompt.Target.Api => Begin(conversation, apiProvider ?? "custom", apiName, model, action),
            AgentPrompt.Target.Gemini => Begin(conversation, "gemini", "Gemini", model, action),
            AgentPrompt.Target.Copilot => Begin(conversation, "copilot", "Microsoft Copilot", model, action),
            AgentPrompt.Target.DeepSeekChat => Begin(conversation, "deepseek", "DeepSeek Chat", model, action),
            AgentPrompt.Target.Qira => Begin(conversation, "qira", "Lenovo Qira", "híbrido", action),
            AgentPrompt.Target.Antigravity => Begin(conversation, "antigravity", "Google Antigravity", model, action),
            _ => null,
        };

    public string Begin(string conversation, string provider, string name, string? model, bool action = false)
    {
        string run = Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            var now = Now();
            Expire(now);
            _sessions[conversation] = new AgentSession { Kind = Kind, Id = "api:" + conversation, ProviderId = provider,
                AgentName = name, Title = action ? "Ação na barra" : "Conversa na barra", Model = model, TurnId = run, State = AgentState.WaitingResponse,
                Caption = "Solicitação enviada · aguardando resposta", StartedAt = now, LastActivity = now,
                ObservationSource = action ? "Menu Ações da barra" : "Requisição do chat da barra" };
        }
        SessionsChanged?.Invoke(this, EventArgs.Empty); return run;
    }
    public void AttachAntigravity(string conversation, string run, string id)
    {
        lock (_gate)
            if (_sessions.TryGetValue(conversation, out var session) && session.TurnId == run
                && !session.ExecutionEnded && session.ProviderId == "antigravity")
                session.TaskFile = TaskChecklist.AntigravityFile(id);
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ObserveResponse(string conversation, string run, string text)
    {
        // Uma lista ilustrativa pode acompanhar a resposta, mas não comprova execução.
        var steps = text.Length <= 64 * 1024 && text.Contains('[') ? TaskChecklist.Parse(text).Take(100).ToList() : [];
        lock (_gate)
        {
            if (!_sessions.TryGetValue(conversation, out var session) || session.TurnId != run
                || session.ExecutionEnded || session.ResponseSteps.SequenceEqual(steps)) return;
            session.ResponseSteps = steps;
        }
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Receiving(string conversation, string run) => Update(conversation, run, AgentState.Running, "Recebendo resposta", false);
    public void End(string conversation, string run, bool cancelled, string? error) => Update(conversation, run,
        cancelled ? AgentState.Interrupted : error is not null ? AgentState.Error : AgentState.Completed,
        cancelled ? "Solicitação interrompida" : error is not null ? "Falha na solicitação" : "Resposta concluída · ações propostas podem estar pendentes", true);
    private void Update(string conversation, string run, AgentState state, string caption, bool ended)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(conversation, out var session) || session.TurnId != run || session.ExecutionEnded) return;
            session.State = state; session.Caption = caption; session.ExecutionEnded = ended; session.LastActivity = Now();
        }
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }
}

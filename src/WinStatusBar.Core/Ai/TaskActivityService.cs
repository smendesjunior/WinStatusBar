namespace WinStatusBar.Core.Ai;

/// <summary>Agrega as sessões de todos os provedores e escolhe a sessão prioritária exibida na barra.</summary>
public sealed class TaskActivityService
{
    private readonly List<IAgentActivityProvider> _providers = new();
    public event EventHandler? Changed;

    public void Add(IAgentActivityProvider provider)
    {
        _providers.Add(provider);
        provider.SessionsChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool IsEnabled(AgentKind kind) => EnabledKinds.Contains(kind);
    public HashSet<AgentKind> EnabledKinds { get; } = [AgentKind.Codex, AgentKind.Claude, AgentKind.Local, AgentKind.Api, AgentKind.Qira];

    public IReadOnlyList<AgentSession> AllSessions() =>
        _providers.Where(p => EnabledKinds.Contains(p.Kind)).SelectMany(p => p.Sessions)
            .OrderBy(s => Rank(s.State)).ThenByDescending(s => s.LastActivity).ToList();

    public static AgentSession? ChoosePriority(IEnumerable<AgentSession> sessions, string? pinned, AgentKind? foreground)
        => ChooseByKey(sessions, pinned, foreground?.Key());

    public static string? ForegroundKey(string processName)
    {
        if (processName.Contains("codex", StringComparison.OrdinalIgnoreCase) || processName.Contains("chatgpt", StringComparison.OrdinalIgnoreCase)) return "codex";
        if (processName.Contains("claude", StringComparison.OrdinalIgnoreCase)) return "claude";
        if (processName.Equals("QuantumAI.Hub", StringComparison.OrdinalIgnoreCase)) return "qira";
        if (processName.Equals("Antigravity", StringComparison.OrdinalIgnoreCase)) return "ai:antigravity";
        return null;
    }

    /// <summary>
    /// Prioridade: sessão fixada → espera por autorização/resposta → executando → concluída/erro recente → ociosa recente.
    /// Empates favorecem o agente cujo aplicativo está em primeiro plano e, depois, a atividade mais recente.
    /// </summary>
    public static AgentSession? ChooseByKey(IEnumerable<AgentSession> sessions, string? pinned, string? foreground)
    {
        if (!string.IsNullOrWhiteSpace(pinned) && pinned != "auto")
        {
            if (pinned is "codex" or "claude" or "local" or "qira" || pinned.StartsWith("ai:", StringComparison.Ordinal))
                sessions = sessions.Where(s => s.AgentKey == pinned);
            else if (sessions.FirstOrDefault(s => s.Id == pinned) is { } byId) return byId;
        }
        return sessions
            // Uma espera antiga não deve ocultar trabalho confirmado. A fixação por sessão acima continua absoluta.
            .OrderBy(s => s.State.IsActive() && !s.ObservationStale ? 0 : 1)
            .ThenBy(s => Rank(s.State))
            .ThenBy(s => s.ObservationStale)
            // Inferência local em andamento é o que está de fato processando na máquina: vence empates entre "Executando".
            .ThenByDescending(s => s.Kind == AgentKind.Local && s.State == AgentState.Running)
            // Quem recebeu o trabalho delegado vence o empate com o agente que só espera a resposta dele.
            .ThenByDescending(s => s.Delegated && s.State.IsActive())
            .ThenByDescending(s => foreground is not null && s.AgentKey == foreground)
            .ThenByDescending(s => s.LastActivity)
            .FirstOrDefault();
    }

    internal static int Rank(AgentState s) => s switch
    {
        AgentState.WaitingApproval => 0,
        AgentState.WaitingInput => 1,
        AgentState.Running or AgentState.WaitingResponse => 2,
        AgentState.Unknown => 3,
        AgentState.Interrupted => 4,
        AgentState.Error => 3,
        AgentState.Completed => 4,
        _ => 5,
    };
}

/// <summary>Cotas exibidas na barra (com tratamento de janelas expiradas).</summary>
public static class QuotaService
{
    internal static string DurationLabel(int minutes)
    {
        int days = minutes / 1440, hours = minutes / 60 % 24, rest = minutes % 60;
        return (days > 0 ? $"{days}d" : "") + (hours > 0 ? $"{hours}h" : "") + (rest > 0 ? $"{rest}min" : "");
    }

    public static string Summary(QuotaSnapshot? quota, bool showRemaining, DateTimeOffset now)
    {
        if (quota?.HasWindows != true) return Text(null, showRemaining, now);
        return string.Join(" · ", new[] { quota.Primary, quota.Secondary }.OfType<QuotaWindow>()
            .Select(w => $"{w.Label} {Text(w, showRemaining, now)}"));
    }

    public static string Text(QuotaWindow? w, bool showRemaining, DateTimeOffset now)
    {
        if (w is null) return global::WinStatusBar.Core.LocalizedText.T("Indisponível");
        if (w.IsExpired(now)) return "—"; // janela renovada após o último dado observado: aguarda novo dado real
        double v = showRemaining ? w.RemainingPercent : w.UsedPercent;
        return Math.Round(v).ToString("0") + " %";
    }

    public static double? Value(QuotaWindow? w, bool showRemaining, DateTimeOffset now)
    {
        if (w is null) return null;
        if (w.IsExpired(now)) return null;
        return showRemaining ? w.RemainingPercent : w.UsedPercent;
    }
}

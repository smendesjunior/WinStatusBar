using WinStatusBar.Core.Ai.Codex.ApiResume;

namespace WinStatusBar.Core.Ai;

/// <summary>Os identificadores necessários aos comandos ficam separados dos textos da interface.</summary>
public static class ActivityPrivacy
{
    public readonly record struct SessionText(string Agent, string Title, string? Caption, string? Project, string? Source);

    public static SessionText Session(AgentSession session, bool hide)
    {
        if (!hide) return new(session.DisplayAgent, session.DisplayTitle, session.Caption, session.ProjectDir, session.ObservationSource);
        // Inclusive o nome de uma API própria é editável pela pessoa.
        string agent = session.Kind == AgentKind.Api ? session.ProviderId switch
        {
            "gemini" => "Gemini", "deepseek" => "DeepSeek", "grok" => "Grok",
            "copilot" => "Copilot", "antigravity" => "Google Antigravity", "qira" => "Lenovo Qira",
            _ => "API"
        } : session.Kind.Display();
        return new(agent, $"Tarefa do {agent}", session.State.ToPt(), null, null);
    }

    public static IReadOnlyList<ActivityStep> Steps(IReadOnlyList<ActivityStep> steps, bool hide) =>
        !hide ? steps : steps.Select((s, i) => new ActivityStep($"Etapa {i + 1}", s.Status)).ToArray();

    public static ApiResumeJob Job(ApiResumeJob job, bool hide) => !hide ? job : new ApiResumeJob
    {
        Id = job.Id, ThreadId = job.ThreadId, Title = AgentKind.Codex.Display(),
        State = job.State, StartedAt = job.StartedAt, EndedAt = job.EndedAt, ForceOffered = job.ForceOffered,
        Tokens = job.Tokens, Spend = job.Spend, SpendAt = job.SpendAt
    };
}

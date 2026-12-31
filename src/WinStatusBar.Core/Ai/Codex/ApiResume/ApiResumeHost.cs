namespace WinStatusBar.Core.Ai.Codex.ApiResume;

/// <summary>Balão da continuação; o clique abre a conversa (codex://threads/&lt;ThreadId&gt;) quando há uma.</summary>
public sealed record ApiResumeNotice(string Title, string Message, string? ThreadId);

/// <summary>Quem inicia e confere o processo do Codex (trocado por uma versão falsa nos testes).</summary>
public interface IApiResumeLauncher
{
    /// <summary>Chama registrar com o processo suspenso. Se falhar, o filho não pode executar.</summary>
    DetachedStart Start(string exe, IReadOnlyList<string> args, string cwd, string stdoutFile, string stderrFile,
        IReadOnlyDictionary<string, string?> env, Action<DetachedStart> registrar);
    ProcessIdentity Inspect(int pid, DateTimeOffset createdAt, string image);
    bool KillTree(int pid, DateTimeOffset createdAt, string image);
}

public enum ProcessIdentity { Same, Gone, Unknown }

public sealed class DetachedProcessLauncher : IApiResumeLauncher
{
    public DetachedStart Start(string exe, IReadOnlyList<string> args, string cwd, string stdoutFile, string stderrFile,
        IReadOnlyDictionary<string, string?> env, Action<DetachedStart> registrar) =>
        DetachedProcess.Start(exe, args, cwd, stdoutFile, stderrFile, env, registrar);
    public ProcessIdentity Inspect(int pid, DateTimeOffset createdAt, string image) => DetachedProcess.Inspect(pid, createdAt, image);
    public bool KillTree(int pid, DateTimeOffset createdAt, string image) => DetachedProcess.KillTree(pid, createdAt, image);
}

/// <summary>O que o supervisor precisa da barra (a barra implementa; os testes usam uma versão falsa).</summary>
public interface IApiResumeHost
{
    DateTimeOffset Now { get; }
    bool Enabled { get; }
    bool ScreenOn { get; }
    QuotaSnapshot? CodexQuota { get; }
    DashboardSnapshot? Dashboard { get; }
    string? FindCodexExecutable();
    /// <summary>Carrega a chave só para o início; <paramref name="sourceName"/> é o nome da fonte (nunca a chave).</summary>
    string? LoadKey(out string sourceName);
    string? ReadCodexConfig();
    Task<ModelCheck> CheckModelAsync(string model, string apiKey, bool fresh, CancellationToken ct);
    CodexModelLevels.Levels? Levels(string model);
    bool DirectoryExists(string path);
    RolloutTail? ReadTail(string rolloutPath);
    ThreadLockState ProbeLock(string threadId);
    bool ChatGptAppRunning();
    /// <summary>Espera o app do ChatGPT/Codex terminar, sem sondar (aguarda os processos).</summary>
    Task WaitChatGptExitAsync(CancellationToken ct);
    /// <summary>Tokens do turno com gatilho "exec" iniciado depois de <paramref name="startedAt"/>.</summary>
    TokenUsage? ExecTurnTokens(string threadId, DateTimeOffset startedAt);
    void RequestDashboardRefresh();
    Task<InterruptOutcome> SendInterruptAsync(int pid, DateTimeOffset createdAt, string image);
    void SetNote(string threadId, string? note, DateTimeOffset? keepUntil);
    void Notify(ApiResumeNotice notice);
    /// <summary>Confirma a tentativa só depois que a interface puder tratar o aviso.</summary>
    void NotifyResult(ApiResumeNotice notice, Action attempted) { Notify(notice); attempted(); }
    void Log(string line);
}

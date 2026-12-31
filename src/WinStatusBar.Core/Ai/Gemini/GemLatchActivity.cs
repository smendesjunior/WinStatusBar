using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace WinStatusBar.Core.Ai.Gemini;

/// <summary>
/// Tarefa que o GemLatch Switch entregou ao Gemini (em geral um pedido do Antigravity), lida do arquivo de estado que
/// o GemLatch grava a cada passo. O arquivo não tem o texto do pedido: só rota, projeto, último passo e horários.
/// </summary>
public sealed class GemLatchActivity : IAgentActivityProvider
{
    private static readonly string StateFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GemLatch Switch", "estado.json");

    private volatile AgentSession[] _sessions = [];
    public AgentKind Kind => AgentKind.Api;
    public IReadOnlyList<AgentSession> Sessions => _sessions;
    public event EventHandler? SessionsChanged;
    /// <summary>Uma tarefa deixou de estar ativa: a cota do Gemini acabou de mudar.</summary>
    public event Action? TaskEnded;

    private string? _activeId;

    public void Poll()
    {
        string? json = null;
        try { if (File.Exists(StateFile)) json = File.ReadAllText(StateFile); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Observe(json, DateTimeOffset.Now, IsGemLatch);
    }

    internal void Observe(string? json, DateTimeOffset now, Func<int, DateTimeOffset, bool?> alive)
    {
        var previous = _sessions.FirstOrDefault();
        var session = json is null ? null : ParseState(json, now, alive);
        // Arquivo parcial ou indisponível não é evento de término. Mantém a data da última evidência.
        if (session is null && previous is not null && now - previous.LastActivity < TimeSpan.FromHours(12))
        {
            if (previous.ObservationStale) return;
            session = previous.Clone();
            session.ObservationStale = true;
            session.State = AgentState.Unknown;
            session.Caption = "Estado do GemLatch indisponível · conclusão não confirmada";
        }
        if (previous?.Id == session?.Id && previous?.State == session?.State && previous?.Caption == session?.Caption
            && previous?.LastActivity == session?.LastActivity && previous?.ObservationStale == session?.ObservationStale) return;
        bool ended = session is { ExecutionEnded: true, ObservationStale: false } && _activeId == session.Id;
        if (session is null || ended || session.Id != _activeId) _activeId = null;
        if (session?.State.IsActive() == true) _activeId = session.Id;
        _sessions = session is null ? [] : [session];
        SessionsChanged?.Invoke(this, EventArgs.Empty);
        if (ended) TaskEnded?.Invoke();
    }

    internal static bool SameProcess(string name, DateTimeOffset processStarted, DateTimeOffset taskStarted)
        => name.StartsWith("GemLatch", StringComparison.OrdinalIgnoreCase) && processStarted <= taskStarted.AddSeconds(5);

    private static bool? IsGemLatch(int pid, DateTimeOffset started)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return SameProcess(process.ProcessName, process.StartTime, started);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    internal static AgentSession? Parse(string json, DateTimeOffset now, Func<int, bool> alive)
        => ParseState(json, now, (pid, _) => alive(pid));

    private static AgentSession? ParseState(string json, DateTimeOffset now, Func<int, DateTimeOffset, bool?> alive)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("versao", out var version)
                || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int format) || format != 1) return null;
            string id = Text(root, "id");
            if (id.Length == 0 || !Date(root, "atualizado", out var updated) || updated - now > TimeSpan.FromSeconds(30)
                || !root.TryGetProperty("ativo", out var flag) || flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
            bool active = flag.GetBoolean();
            // Tarefa encerrada fica como a última do Gemini por 12 h, como as conversas do chat da barra.
            if (!active && now - updated > TimeSpan.FromHours(12)) return null;

            string route = Text(root, "rota"), step = Text(root, "passo"), project = Text(root, "projeto"), model = Text(root, "modelo");
            var state = Text(root, "estado") switch
            {
                "executando" => AgentState.Running,
                "aguardando_permissao" => AgentState.WaitingApproval,
                "aguardando_voce" => AgentState.WaitingInput,
                "concluido" => AgentState.Completed,
                "interrompido" => AgentState.Interrupted,
                "erro" => AgentState.Error,
                _ => AgentState.Unknown,
            };
            if (state == AgentState.Unknown || active != state.IsActive()) return null;
            string caption = state switch
            {
                AgentState.WaitingApproval => "Aguardando sua permissão na notificação do GemLatch",
                AgentState.WaitingInput => "Aguardando você no GemLatch (login ou verificação)",
                AgentState.Completed => "Resposta entregue pelo GemLatch",
                AgentState.Interrupted => "Pedido interrompido no GemLatch",
                AgentState.Error => "O pedido terminou sem resposta no GemLatch",
                _ => StepText(step, route) + " · GemLatch",
            };
            // O GemLatch fechou no meio do pedido, ou o prazo dele passou sem o arquivo ser atualizado.
            bool hasStart = Date(root, "inicio", out var started);
            if (hasStart && started - updated > TimeSpan.FromSeconds(30)) return null;
            bool hasDeadline = Date(root, "prazo", out var deadline);
            bool lost = active && hasDeadline && now - deadline > TimeSpan.FromMinutes(1);
            if (active && root.TryGetProperty("pid", out var pidValue))
            {
                if (pidValue.ValueKind != JsonValueKind.Number || !pidValue.TryGetInt32(out int pid) || pid <= 0
                    || alive(pid, hasStart ? started : updated) is not { } running) return null;
                lost |= !running;
            }
            if (active && !hasDeadline && now - updated > TimeSpan.FromMinutes(15)) return null;
            if (lost)
            {
                state = AgentState.Interrupted;
                caption = "O GemLatch Switch fechou ou o prazo terminou · entrega não confirmada";
                active = false;
            }

            string name = project.Length == 0 ? "" : Path.GetFileName(project.TrimEnd('\\', '/'));
            return new AgentSession
            {
                Kind = AgentKind.Api,
                Id = "gemlatch:" + id,
                ProviderId = "gemini",
                AgentName = "Gemini",
                Title = name.Length == 0 ? "Análise delegada ao Gemini" : "Análise de " + name,
                Caption = caption,
                ProjectDir = project.Length == 0 ? null : project,
                Model = model.Length == 0 ? null : model,
                State = state,
                StartedAt = hasStart ? started : null,
                ObservationStale = lost,
                LastActivity = updated,
                ExecutionEnded = !active,
                Delegated = true,
                ObservationSource = Text(root, "origem") == "antigravity" ? "GemLatch Switch · pedido do Antigravity" : "GemLatch Switch",
            };
        }
        catch (JsonException) { return null; }
    }

    /// <summary>O passo é o nome da ferramenta do conector (rota pelo site) ou um texto pronto (rota pela API).</summary>
    internal static string StepText(string step, string route) => step switch
    {
        "" => route == "api" ? "Enviando o pedido pela API" : route == "assistido" ? "Aguardando o envio no Gemini" : "Enviando o pedido ao Gemini",
        "tools/list" => "Conector consultado",
        "get_pending_task" => "Tarefa recebida",
        "workspace_snapshot" => "Vendo a estrutura do projeto",
        "code_outline" => "Lendo o esboço do código",
        "code_search" => "Pesquisando no código",
        "batch_read" => "Lendo arquivos",
        "report_task_done" => "Entregando a resposta",
        _ => step.Contains("(falha", StringComparison.Ordinal) || step.Contains("(bloqueada)", StringComparison.Ordinal) ? "Uma leitura falhou; tentando de novo" : step,
    };

    private static string Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";

    private static bool Date(JsonElement root, string name, out DateTimeOffset date) =>
        DateTimeOffset.TryParse(Text(root, name), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out date);
}

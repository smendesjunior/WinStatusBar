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

    public void Poll()
    {
        AgentSession? session;
        try { session = File.Exists(StateFile) ? Parse(File.ReadAllText(StateFile), DateTimeOffset.Now, IsGemLatch) : null; }
        catch (IOException) { return; } // gravação em andamento: fica com a última leitura
        catch (UnauthorizedAccessException) { return; }
        var previous = _sessions.FirstOrDefault();
        if (previous?.Id == session?.Id && previous?.State == session?.State && previous?.Caption == session?.Caption
            && previous?.LastActivity == session?.LastActivity) return;
        _sessions = session is null ? [] : [session];
        SessionsChanged?.Invoke(this, EventArgs.Empty);
        if (previous is not null && previous.State.IsActive()
            && (session is null || session.Id != previous.Id || !session.State.IsActive())) TaskEnded?.Invoke();
    }

    private static bool IsGemLatch(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return process.ProcessName.StartsWith("GemLatch", StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    internal static AgentSession? Parse(string json, DateTimeOffset now, Func<int, bool> alive)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string id = Text(root, "id");
            if (id.Length == 0 || !Date(root, "atualizado", out var updated)) return null;
            bool active = root.TryGetProperty("ativo", out var flag) && flag.ValueKind == JsonValueKind.True;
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
                _ => active ? AgentState.Running : AgentState.Completed,
            };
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
            int pid = 0;
            bool pidKnown = root.TryGetProperty("pid", out var pidValue) && pidValue.ValueKind == JsonValueKind.Number && pidValue.TryGetInt32(out pid);
            bool lost = active && (pidKnown && !alive(pid)
                || Date(root, "prazo", out var deadline) && now > deadline.AddMinutes(1));
            if (lost) { state = AgentState.Interrupted; caption = "O GemLatch Switch fechou durante o pedido"; active = false; }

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
                StartedAt = Date(root, "inicio", out var started) ? started : null,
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

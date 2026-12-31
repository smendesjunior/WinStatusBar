using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Codex;
using WinStatusBar.Core.Integration;

namespace WinStatusBar.Services;

/// <summary>
/// Corrigir problemas das IAs (menu "…" da barra e Configurações › Codex e modelos). Confere, em sequência, tudo de que as IAs da
/// barra e do Codex dependem e conserta sozinho o que dá:
/// - integrações da barra (atividade do Claude Code e do Codex) e a ligação do Claude Code com a barra;
/// - encaminhador do Codex (porta 11435): parado, travado, porta tomada pelo encaminhador antigo, config.toml alterado por
///   outro programa, IAs da barra fora do seletor, início com o Windows apagado;
/// - ponte antiga da barra (porta 11437), Ollama parado, Lenovo Qira (serviço de modelos, núcleo travado, ponte 9339);
/// - logins do Gemini e do Copilot, WebView2 e, no fim, a verificação dos modelos (listas da barra e do Codex).
/// O que depende da pessoa (login, administrador) volta como pendência, com o botão certo.
/// "Refazer todas as ligações" (<c>force</c>) refaz tudo mesmo sem erro detectado: salvaguarda para falhas que a
/// conferência não enxerga.
/// </summary>
internal static class AiRepair
{
    public enum Outcome { Ok, Fixed, NeedsYou, Failed, Skipped }

    /// <param name="Action">Botão da linha: "login-gemini", "login-copilot", "qira-ponte", "codex-ligar" ou "verificar:&lt;id&gt;".</param>
    public sealed record Step(string Area, Outcome Outcome, string Detail, string? Action = null);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private static readonly SemaphoreSlim Running = new(1, 1);
    public static bool Busy => Running.CurrentCount == 0;

    /// <summary>Roda a correção. Null quando outra já está em andamento.</summary>
    public static async Task<List<Step>?> RunAsync(bool force, Action<string> progress, CancellationToken ct)
    {
        if (!await Running.WaitAsync(0, ct)) return null;
        try
        {
            App.Log(force ? "Refazer todas as ligações: início" : "Corrigir problemas das IAs: início");
            var steps = new List<Step>();
            progress("Reiniciando as integrações da barra…");
            steps.Add(Integrations());
            progress("Conferindo o Claude Code…");
            steps.Add(await Task.Run(() => ClaudeHooks(force), ct));
            progress("Conferindo a ponte antiga da barra (porta 11437)…");
            steps.Add(await OldBridgeAsync(force, ct));
            progress("Conferindo o Ollama…");
            steps.Add(await OllamaAsync(ct));
            progress("Conferindo o Lenovo Qira…");
            // Qira: confere de verdade (página e núcleo) e reinicia só se não responder; um Qira saudável não é derrubado.
            steps.AddRange(await QiraHubSession.RepairAsync(ct));
            steps.AddRange(await WebSitesAsync(force));
            steps.Add(await Task.Run(WebView2Runtime, ct));
            progress("Verificando os modelos de novo (Gemini e Copilot são lidos dos próprios sites)…");
            var checkStarted = DateTime.Now;
            var result = await CodexIasComponent.RunAsync(["--verificar"], ct);
            CodexIasComponent.NotifyModelsChanged();
            if (!result.Ok) steps.Add(new("Listas de modelos", Outcome.Failed, "A verificação dos modelos falhou: " + result.Mensagem));
            else if (CodexIntegration.LoadReport() is { Servicos: not null } report &&
                     report.VerificadoEm >= checkStarted && report.VerificadoEm <= DateTime.Now)
                steps.AddRange(FromReport(steps, report).ToList());
            else steps.Add(new("Listas de modelos", Outcome.Failed, "A verificação terminou sem um relatório atualizado."));
            App.Log($"Correção das IAs: {steps.Count(s => s.Outcome == Outcome.Fixed)} corrigidos, {steps.Count(s => s.Outcome == Outcome.NeedsYou)} pendências, {steps.Count(s => s.Outcome == Outcome.Failed)} falhas");
            return steps;
        }
        finally { Running.Release(); }
    }

    // ------------------------------------------------------------------ integrações da barra
    private static Step Integrations()
    {
        try
        {
            App.Current.Hub.RestartIntegrations();
            return new("Integrações da barra", Outcome.Fixed, "Reiniciadas (atividade do Claude Code e cotas e tarefas do Codex na barra).");
        }
        catch (Exception ex) { return new("Integrações da barra", Outcome.Failed, "Não reiniciaram: " + ex.Message); }
    }

    private static Step ClaudeHooks(bool force)
    {
        const string area = "Claude Code";
        if (App.Current.Settings.Current.ClaudeIntegrationDeclined)
            return new(area, Outcome.Skipped, "Integração desativada nas configurações.");
        if (AgentPrompt.FindClaudeExecutable() is null) return new(area, Outcome.Skipped, "Não instalado neste PC.");
        string collector = Path.Combine(AppContext.BaseDirectory, "WinStatusBar.Collector.exe");
        try
        {
            bool installed = ClaudeIntegrationInstaller.IsInstalled();
            if (installed && !force) return new(area, Outcome.Ok, "Ligação do Claude Code com a barra ativa.");
            if (!File.Exists(collector)) return new(area, installed ? Outcome.Ok : Outcome.Failed, installed ? "Ligação com a barra ativa." : "O coletor da barra não está nesta instalação; reinstale a barra.");
            ClaudeIntegrationInstaller.Install(collector);
            return new(area, Outcome.Fixed, installed ? "Ligação do Claude Code com a barra refeita." : "A ligação do Claude Code com a barra tinha sumido e foi refeita (com cópia do settings.json).");
        }
        catch (Exception ex) { return new(area, Outcome.Failed, "Ligação com a barra não refeita: " + ex.Message); }
    }

    // ------------------------------------------------------------------ ponte antiga (11437)
    private static async Task<bool> PortOpenAsync(int port, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(2));
            await tcp.ConnectAsync("127.0.0.1", port, limit.Token);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    private static async Task<Step> OldBridgeAsync(bool force, CancellationToken ct)
    {
        const string area = "Ponte antiga da barra (11437)";
        int? port = null;
        try { using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(CodexBridgeHost.InfoPath)); port = doc.RootElement.GetProperty("port").GetInt32(); } catch { }
        if (!force && port is { } p && await PortOpenAsync(p, ct)) return new(area, Outcome.Ok, $"Respondendo na porta {p} (conversas antigas do Codex).");
        CodexBridgeHost.Stop();
        CodexBridgeHost.Start();
        port = null;
        try { using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(CodexBridgeHost.InfoPath)); port = doc.RootElement.GetProperty("port").GetInt32(); } catch { }
        return port is { } q && await PortOpenAsync(q, ct)
            ? new(area, Outcome.Fixed, force ? $"Reiniciada (porta {q})." : $"Não respondia e foi reiniciada (porta {q}).")
            : new(area, Outcome.Failed, "Não reiniciou: nenhuma porta livre. Feche e abra a barra.");
    }

    // ------------------------------------------------------------------ Ollama
    private static string? OllamaExe()
    {
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", "ollama.exe");
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            if (File.Exists(Path.Combine(dir.Trim(), "ollama.exe"))) return Path.Combine(dir.Trim(), "ollama.exe");
        return null;
    }

    private static async Task<bool> OllamaUpAsync(CancellationToken ct)
    {
        try { using var r = await Http.GetAsync("http://127.0.0.1:11434/api/version", ct); return r.IsSuccessStatusCode; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    private static async Task<Step> OllamaAsync(CancellationToken ct)
    {
        const string area = "Ollama (IA local)";
        string? exe = OllamaExe();
        if (await OllamaUpAsync(ct)) return new(area, Outcome.Ok, "Respondendo (porta 11434).");
        if (exe is null) return new(area, Outcome.Skipped, "Não instalado neste PC.");
        try
        {
            // O app da bandeja do Ollama sobe o servidor; sem ele, o próprio servidor.
            string app = Path.Combine(Path.GetDirectoryName(exe)!, "ollama app.exe");
            if (File.Exists(app)) Process.Start(new ProcessStartInfo(app) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(app)! })?.Dispose();
            else Process.Start(new ProcessStartInfo(exe, "serve") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        }
        catch (Exception ex) { return new(area, Outcome.Failed, "Estava parado e não abriu: " + ex.Message); }
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(750, ct);
            if (await OllamaUpAsync(ct)) return new(area, Outcome.Fixed, "Estava parado e foi aberto.");
        }
        return new(area, Outcome.Failed, "Estava parado e não respondeu em 30 s. Abra o Ollama pelo menu Iniciar.");
    }

    // ------------------------------------------------------------------ Gemini e Copilot (páginas da barra)
    private static string Profile(string folder) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinStatusBar", folder, "Profile");

    private static async Task<List<Step>> WebSitesAsync(bool force)
    {
        var steps = new List<Step>();
        foreach (var (area, folder, signedIn, reset, action) in new (string, string, bool, Func<Task<bool>>, string)[]
                 {
                     ("Gemini (conta Google)", "GoogleWeb", GeminiWebSession.SignedIn, GeminiWebSession.ResetAsync, "login-gemini"),
                     ("Microsoft Copilot", "CopilotWeb", CopilotWebSession.SignedIn, CopilotWebSession.ResetAsync, "login-copilot"),
                 })
        {
            if (!Directory.Exists(Profile(folder))) { steps.Add(new(area, Outcome.Skipped, "Não usado neste PC (sem login na barra).")); continue; }
            if (!signedIn) { steps.Add(new(area, Outcome.NeedsYou, "Sem login na barra: entre na conta para usar na barra e no Codex.", action)); continue; }
            if (!force) { steps.Add(new(area, Outcome.Ok, "Com login.")); continue; }
            bool done = false;
            try { done = await reset(); } catch { }
            steps.Add(done ? new(area, Outcome.Fixed, "Página escondida reaberta (a próxima pergunta abre uma nova, com o mesmo login).")
                : new(area, Outcome.Skipped, "Respondendo agora ou com a janela de login aberta; a página não foi reaberta."));
        }
        return steps;
    }

    private static Step WebView2Runtime()
    {
        const string client = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        foreach (var (hive, path) in new[] { (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\" + client), (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\" + client), (Microsoft.Win32.Registry.CurrentUser, @"Software\" + client) })
        {
            try
            {
                using var key = hive.OpenSubKey(path);
                if (key?.GetValue("pv") is string pv && pv.Length > 0 && pv != "0.0.0.0") return new("WebView2 (páginas do Gemini, Copilot e Qira)", Outcome.Ok, "Instalado (versão " + pv + ").");
            }
            catch { }
        }
        return new("WebView2 (páginas do Gemini, Copilot e Qira)", Outcome.NeedsYou, "O Microsoft Edge WebView2 Runtime não foi encontrado. Instale a versão mais nova da barra (o instalador o instala sozinho).");
    }

    // ------------------------------------------------------------------ relatório da verificação
    /// <summary>IAs que falharam ou pedem algo na verificação dos modelos (sem repetir o que já está na lista).</summary>
    private static IEnumerable<Step> FromReport(List<Step> done, CodexIntegration.Report report)
    {
        foreach (var s in report.Servicos)
        {
            if (s.Falhou)
                yield return new(s.Nome, Outcome.Failed, $"Não foi possível ler agora: {s.Motivo}.", s.Id is { Length: > 0 } id ? "verificar:" + id : null);
            else if (s.Id == "claude" && s.Total == 0 && s.Motivo is { } why && why.Contains("conta", StringComparison.OrdinalIgnoreCase))
                yield return new(s.Nome, Outcome.NeedsYou, "Claude Code sem conta conectada: abra um terminal, rode \"claude\" e entre na conta (/login).");
            else if (s.Login is "gemini" or "copilot" && done.All(d => d.Action != "login-" + s.Login))
                yield return new(s.Nome, Outcome.NeedsYou, char.ToUpper(s.Motivo![0]) + s.Motivo[1..] + ".", "login-" + s.Login);
        }
        int ok = report.Servicos.Count(s => s.Total > 0 && !s.Falhou);
        yield return new("Listas de modelos", report.Servicos.Any(s => s.Falhou) ? Outcome.Skipped : Outcome.Ok, $"Modelos verificados: {ok} IAs com opções nas listas da barra.");
    }

    /// <summary>Ativa a ponte do Qira (administrador) e confere o Qira de novo.</summary>
    public static Task<string> EnableQiraBridgeAsync() => QiraHubSession.EnableBridgeAsync();
}

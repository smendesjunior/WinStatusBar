using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;
using CodexIAs.Providers;
using WinStatusBar.Core.Ai.Codex;

namespace CodexIAs;

/// <summary>
/// IAs da barra no Codex (parte do pacote da WinStatusBar, na pasta Automation). Sem janela.
///   WinStatusBar.CodexIAs.exe                     encaminhador do Codex (porta 11435; só com a ligação ligada)
///   WinStatusBar.CodexIAs.exe --desligar          desfaz a ligação (config.toml de antes) e encerra
///   WinStatusBar.CodexIAs.exe --verificar [--remover-obsoletos]   relê as IAs e atualiza a barra e o Codex
///   WinStatusBar.CodexIAs.exe --entrar copilot    janela de login do Copilot (ou gemini), com o perfil da barra
///   WinStatusBar.CodexIAs.exe --sondar copilot    diagnóstico da página (sonda-copilot.json)
///   WinStatusBar.CodexIAs.exe --sair              encerra o encaminhador
/// Cada pedido da barra usa um arquivo próprio. Comandos avulsos continuam a gravar comando.json.
/// </summary>
internal static class Program
{
    private const string ServiceMutex = GatewayHealth.ServiceMutex;
    private const string CheckMutex = @"Local\WinStatusBar.CodexIAs.Verificacao";
    private static string QuitEventName => WinStatusBar.Core.Integration.InstalledProcesses.ExitEvent(
        CodexIntegration.QuitEventName, Environment.ProcessPath!);

    public static string Version { get; } = (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0").Split('+')[0];

    private static readonly HttpClient Local = CreateLocal();
    private static HttpClient CreateLocal()
    {
        var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri($"http://127.0.0.1:{Paths.GatewayPort}"), Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.Add(CodexIntegration.CommandHeader, CodexIntegration.CommandValue);
        return http;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // Roda escondido: um erro inesperado vai para o registro, nunca para uma janela de erro na frente da pessoa.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("Erro inesperado (interface): " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Erro inesperado: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write("Erro inesperado (tarefa): " + e.Exception.GetBaseException().Message); e.SetObserved(); };
        string command = args.FirstOrDefault()?.ToLowerInvariant() ?? "";
        WebSite? Site(int i) => args.Length > i ? args[i].ToLowerInvariant() switch { "copilot" => WebSite.Copilot, "gemini" => WebSite.Gemini, _ => null } : null;
        Paths.MigrateOldData();

        int request = Array.IndexOf(args, "--pedido");
        Guid? requestId = request >= 0 && request + 1 < args.Length && Guid.TryParseExact(args[request + 1], "N", out var parsed)
            ? parsed : null;
        switch (command)
        {
            case "--sair": return QuitService() ? 0 : 1;
            case "--ligar": return 1;
            case "--desligar": return RunCommand("desligar", requestId, DisableAsync);
            case "--verificar":
                bool remove = args.Any(a => a.Equals("--remover-obsoletos", StringComparison.OrdinalIgnoreCase));
                int ia = Array.FindIndex(args, a => a.Equals("--ia", StringComparison.OrdinalIgnoreCase));
                string? only = ia >= 0 && ia + 1 < args.Length ? args[ia + 1] : null;
                return RunCommand("verificar", requestId, () => CheckAsync(remove, only));
        }
        if (command == "--entrar" && Site(1) is { } login)
        {
            using var ui = new Control(); ui.CreateControl(); Ui.Init();
            _ = WebChatProvider.ShowLoginAsync(login);
            Application.Run();
            return 0;
        }
        if (command == "--sondar" && Site(1) is { } probeSite)
        {
            using var ui = new Control(); ui.CreateControl(); Ui.Init();
            var provider = new WebChatProvider(probeSite);
            _ = Task.Run(async () =>
            {
                try { await Ui.Run(async () => { await provider.ProbeAsync(CancellationToken.None); return true; }); }
                catch (Exception ex) { Log.Write("Sondagem: " + ex); }
                finally { Application.Exit(); }
            });
            Application.Run();
            return 0;
        }
        return RunService();
    }

    // ------------------------------------------------------------------ encaminhador (serviço em segundo plano)
    private static int RunService()
    {
        using var instance = new Mutex(true, ServiceMutex, out bool first);
        if (!first) return 0;
        if (!CodexIntegration.GatewayWanted()) { Log.Write("Encaminhador não iniciado: a ligação com o Codex está desligada e nenhum programa do PC (Office) usa as IAs da barra"); return 0; }

        using var host = new Control(); host.CreateControl(); Ui.Init();
        var registry = new ModelRegistry();
        async Task<(int, JsonNode)> Command(string name, JsonNode? body, CancellationToken ct)
        {
            switch (name)
            {
                case "verificar":
                    bool remove = body?["removerObsoletos"] is JsonValue v && v.TryGetValue<bool>(out bool r) && r;
                    string? only = body?["ia"] is JsonValue o && o.TryGetValue<string>(out var id) && id.Length > 0 ? id : null;
                    var report = await registry.CheckAsync(remove, ct, only);
                    return (200, JsonNode.Parse(CodexIntegration.Serialize(report))!);
                case "modelos":
                    // Consulta somente a lista guardada. Um catálogo vazio também pode ser um resultado válido.
                    var models = registry.Models;
                    return (200, new JsonObject { ["modelos"] = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(models.OrderBy(m => m.Provider).ThenBy(m => m.DisplayName).ToList())) });
                case "sair":
                    try { host.BeginInvoke(new Action(Application.Exit)); } catch { }
                    return (200, new JsonObject { ["ok"] = true });
                default:
                    return (404, new JsonObject { ["error"] = new JsonObject { ["message"] = "Comando desconhecido: " + name } });
            }
        }
        using var gateway = Gateway.Start(registry, Command);
        if (gateway is null) return 1;
        Log.Write($"Encaminhador do Codex iniciado (pid {Environment.ProcessId}, versão {Version}, porta {Paths.GatewayPort}, {registry.Models.Count} opções da barra)");
        using var checks = new CancellationTokenSource();
        _ = Task.Run(() => ScheduleAsync(registry, checks.Token));

        using var quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
        var watcher = new Thread(() => { quitEvent.WaitOne(); try { host.BeginInvoke(new Action(Application.Exit)); } catch { } }) { IsBackground = true };
        watcher.Start();
        Application.Run();
        checks.Cancel();
        Log.Write("Encaminhador do Codex encerrado");
        return 0;
    }

    private static async Task ScheduleAsync(ModelRegistry registry, CancellationToken ct)
    {
        try
        {
            if (!registry.NeedsInitialCheck)
                await Task.Delay(AutoCheckDue(CodexIntegration.LoadReport()?.VerificadoEm, DateTime.Now), ct);
            while (!ct.IsCancellationRequested)
            {
                try { await registry.CheckAsync(false, ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Write("Verificação automática: " + ex.Message); }
                await Task.Delay(AutoCheckInterval, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Intervalo da verificação automática dos modelos.</summary>
    internal static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(6);
    /// <summary>Espera mínima depois de iniciar (o Windows e a barra ainda abrindo).</summary>
    internal static readonly TimeSpan AutoCheckMinDelay = TimeSpan.FromMinutes(3);

    /// <summary>Quando fazer a primeira verificação automática: 3 min depois de abrir, ou quando a última fizer 6 h.</summary>
    internal static TimeSpan AutoCheckDue(DateTime? lastCheck, DateTime now)
    {
        if (lastCheck is not { } last) return AutoCheckMinDelay;
        var remaining = last + AutoCheckInterval - now;
        return remaining < AutoCheckMinDelay ? AutoCheckMinDelay : remaining > AutoCheckInterval ? AutoCheckInterval : remaining;
    }

    /// <summary>O encaminhador em execução é este componente (e não outro programa na porta 11435).</summary>
    private static Task<GatewayState> StatusAsync() => GatewayHealth.CheckAsync(Environment.ProcessPath ?? "", Version);
    private static async Task<bool> ServiceRunningAsync() => await StatusAsync() == GatewayState.Online;

    private static bool QuitService()
    {
        try { using var quit = EventWaitHandle.OpenExisting(QuitEventName); quit.Set(); return true; } catch { return false; }
    }

    // ------------------------------------------------------------------ comandos (aba Modelos da barra)
    private static int RunCommand(string name, Guid? requestId, Func<Task<(bool Ok, string Message)>> work)
    {
        (bool Ok, string Message) result;
        try { result = Task.Run(work).GetAwaiter().GetResult(); }
        catch (Exception ex) { result = (false, ex.Message); Log.Write($"Comando {name}: {ex}"); }
        try { CodexIntegration.SaveCommand(new(name, result.Ok, result.Message, DateTime.Now, requestId)); } catch { }
        Log.Write($"Comando {name}: {(result.Ok ? "ok" : "falhou")} · {result.Message}");
        return result.Ok ? 0 : 1;
    }

    private static async Task<(bool, string)> DisableAsync()
    {
        // Com o suplemento do Office usando as IAs da barra, o encaminhador continua rodando para ele.
        bool office = File.Exists(CodexIntegration.OfficeClientFile);
        if (!office && await ServiceRunningAsync())
        {
            try { using var empty = new StringContent(""); await Local.PostAsync("/codexias/sair", empty); } catch { }
            for (int i = 0; i < 40 && await ServiceRunningAsync(); i++) await Task.Delay(250);
        }
        await CodexConfig.DisableAsync(CancellationToken.None);
        return (true, "Desligado: o Codex voltou à configuração de antes." + (office ? " O encaminhador continua ligado para o suplemento do Office." : ""));
    }

    private static async Task<(bool, string)> CheckAsync(bool removeObsolete, string? only = null)
    {
        CodexIntegration.Report? report = null;
        var status = await StatusAsync();
        if (status is not (GatewayState.Missing or GatewayState.Online) && CodexIntegration.GatewayWanted())
            return (false, GatewayHealth.Notice(status));
        if (status == GatewayState.Online)
        {
            // Corpo com tamanho conhecido (Content-Length): o encaminhador não aceita envio em partes ("chunked").
            using var body = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { removerObsoletos = removeObsolete, ia = only }), System.Text.Encoding.UTF8, "application/json");
            using var response = await Local.PostAsync("/codexias/verificar", body);
            report = CodexIntegration.ParseReport(await response.Content.ReadAsStringAsync());
            if (!response.IsSuccessStatusCode || report is null) return (false, $"O encaminhador respondeu {(int)response.StatusCode}.");
        }
        else
        {
            // Semáforo com nome (e não Mutex): a espera e a liberação acontecem em threads diferentes (await).
            using var turn = new Semaphore(1, 1, CheckMutex);
            if (!turn.WaitOne(TimeSpan.FromMinutes(10))) return (false, "Outra verificação está em andamento.");
            try
            {
                // Sem o encaminhador: a verificação roda aqui, com a thread da interface que as páginas escondidas precisam.
                var done = new TaskCompletionSource<CodexIntegration.Report>(TaskCreationOptions.RunContinuationsAsynchronously);
                var thread = new Thread(() =>
                {
                    using var host = new Control(); host.CreateControl(); Ui.Init();
                    _ = Task.Run(async () =>
                    {
                        try { done.SetResult(await new ModelRegistry().CheckAsync(removeObsolete, CancellationToken.None, only)); }
                        catch (Exception ex) { done.SetException(ex); }
                        finally { try { host.BeginInvoke(new Action(Application.ExitThread)); } catch { } }
                    });
                    Application.Run();
                });
                thread.SetApartmentState(ApartmentState.STA);
                thread.IsBackground = true;
                thread.Start();
                report = await done.Task;
            }
            finally { turn.Release(); }
        }
        // As linhas da OpenAI já contam os modelos novos e os que saíram dela.
        int novos = report.Servicos.Sum(s => s.Novos.Count), sairam = report.Servicos.Sum(s => s.Sairam.Count);
        int noCodex = report.Servicos.Count(s => s.Total > 0 && !s.Falhou), falhas = report.Servicos.Count(s => s.Falhou);
        return (true, $"Verificado: {noCodex} IAs com opções; {novos} novidades, {sairam} saíram" + (falhas > 0 ? $"; {falhas} com falha (tente de novo nelas)." : "."));
    }
}

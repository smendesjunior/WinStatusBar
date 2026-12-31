using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WinStatusBar.Core.Ai.Codex;

namespace WinStatusBar.Services;

/// <summary>
/// O componente das IAs no Codex (Automation\WinStatusBar.CodexIAs.exe): encaminhador do Codex e verificação de
/// modelos. A barra o inicia ao abrir quando a ligação com o Codex está ligada (ele continua rodando com a barra fechada)
/// e o usa pela aba Configurações › Codex e modelos.
/// </summary>
internal static class CodexIasComponent
{
    public static string ExePath => Path.Combine(AppContext.BaseDirectory, "Automation", CodexIntegration.ExeName);
    public static bool Available => File.Exists(ExePath);
    public static bool Running => Process.GetProcessesByName(CodexIntegration.ProcessName).Length > 0;

    private static readonly string Version = (typeof(CodexIasComponent).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "0").Split('+')[0];

    private static Task<GatewayState> GatewayOnlineAsync() => GatewayHealth.CheckAsync(ExePath, Version);

    /// <summary>Muda a cada verificação de modelos: as listas guardadas pela barra são lidas de novo.</summary>
    public static int Generation { get; private set; }
    public static void NotifyModelsChanged() => Generation++;

    private static int _commands, _ensuring, _startsWithoutAnswer;
    private static DateTime _nextStartUtc;

    /// <summary>Um comando do componente (--desligar, --verificar…) está rodando: ele mesmo para e inicia o encaminhador.</summary>
    public static bool CommandInFlight => Volatile.Read(ref _commands) > 0;

    /// <summary>
    /// Ligação com o Codex ligada e o encaminhador sem responder (depois de uma atualização, ou porque ele caiu): inicia.
    /// Pode ser chamado de tempos em tempos: não faz nada com a ligação desligada, com o encaminhador respondendo ou com um
    /// comando do componente em andamento.
    /// </summary>
    public static void EnsureRunning() => _ = EnsureRunningAsync();

    /// <summary>True quando iniciou o encaminhador agora.</summary>
    public static async Task<bool> EnsureRunningAsync()
    {
        if (Interlocked.Exchange(ref _ensuring, 1) == 1) return false;
        try
        {
            if (!Available || CommandInFlight || !CodexIntegration.GatewayWanted()) return false;
            var status = await GatewayOnlineAsync().ConfigureAwait(false);
            if (status != GatewayState.Missing)
            {
                if (status == GatewayState.Online) { _startsWithoutAnswer = 0; _nextStartUtc = default; }
                else App.Log("IAs no Codex: " + GatewayHealth.Notice(status));
                return false;
            }
            if (CommandInFlight || !CodexIntegration.GatewayWanted() || DateTime.UtcNow < _nextStartUtc) return false;
            if (++_startsWithoutAnswer >= 3) _nextStartUtc = DateTime.UtcNow.AddMinutes(10);
            using var process = Process.Start(new ProcessStartInfo(ExePath)
                { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(ExePath)! });
            if (process is null) return false;
            for (int attempt = 0; attempt < 8 && !process.HasExited; attempt++)
            {
                await Task.Delay(350).ConfigureAwait(false);
                status = await GatewayOnlineAsync().ConfigureAwait(false);
                if (status != GatewayState.Online || process.HasExited) continue;
                _startsWithoutAnswer = 0;
                _nextStartUtc = default;
                App.Log("IAs no Codex: encaminhador iniciado.");
                return true;
            }
            App.Log("IAs no Codex: " + GatewayHealth.Notice(status));
            return false;
        }
        catch (Exception ex) { App.Log("IAs no Codex: " + ex.Message); return false; }
        finally { Volatile.Write(ref _ensuring, 0); }
    }

    /// <summary>Roda um comando do componente (--desligar, --verificar…) e devolve o resultado gravado por ele.</summary>
    public static async Task<CodexIntegration.CommandResult> RunAsync(string[] args, CancellationToken ct)
    {
        if (!Available) return new(args.FirstOrDefault() ?? "", false, "Componente das IAs no Codex ausente nesta instalação da barra.", DateTime.Now);
        ct.ThrowIfCancellationRequested();
        string operation = (args.FirstOrDefault() ?? "").TrimStart('-').ToLowerInvariant();
        var requestId = Guid.NewGuid();
        var psi = new ProcessStartInfo(ExePath) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(ExePath)! };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("--pedido");
        psi.ArgumentList.Add(requestId.ToString("N"));
        Interlocked.Increment(ref _commands); // enquanto o comando roda, EnsureRunning não inicia o encaminhador por conta própria
        try
        {
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("O componente das IAs no Codex não iniciou.");
            try { await process.WaitForExitAsync(ct); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                CodexIntegration.TakeCommand(requestId, operation, -1);
                throw;
            }
            return CodexIntegration.TakeCommand(requestId, operation, process.ExitCode)
                ?? new(operation, false, $"O componente terminou sem confirmar o comando (código {process.ExitCode}).", DateTime.Now, requestId);
        }
        finally { Interlocked.Decrement(ref _commands); }
    }
}

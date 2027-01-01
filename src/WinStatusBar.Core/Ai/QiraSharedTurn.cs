namespace WinStatusBar.Core.Ai;

/// <summary>
/// Combinado com o Codex IAs (Aplicativos IA\Codex IAs), que usa o mesmo Hub do Qira pelo seletor do Codex (o mesmo
/// código existe lá; nomes e caminho precisam ficar iguais nos dois):
/// - uma pergunta por vez entre os dois apps (trava do Windows com nome, numa thread própria; se o dono cair, o
///   Windows a libera como "abandonada" e o próximo assume);
/// - a hora do último reinício completo do Qira num arquivo comum, para os dois não reiniciarem em sequência.
/// Sem o Codex IAs instalado, ninguém mais pega a trava e nada muda.
/// </summary>
public static class QiraSharedTurn
{
    public const string LockName = @"Local\AplicativosIA.Qira.Vez";
    public static readonly TimeSpan RestartInterval = TimeSpan.FromMinutes(10);
    private static string RestartFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Qira compartilhado", "ultimo-reinicio.txt");

    /// <summary>
    /// Partes do Lenovo Qira (nomes de processo), numa lista só para a barra, as IAs no Codex e o executor. O reinício
    /// completo encerra todas juntas; nenhuma é encerrada sozinha (isso trava o resto).
    /// </summary>
    public static readonly IReadOnlyList<string> ProcessNames =
    [
        "QuantumAI.Hub", "nextmove-bridge", "ProcessHub", "LenovoQiraCore", "mcpMgmtService", "Lenovo Qira.Launcher", "Ludp.Listener",
        "Notification.Listener", "lenovo.pfm.pipe", "LocalAgent", "CreatorIMG.MCPServer", "CatchMeUpMcpServer", "CzCloudMcpServer", "file-search-service",
    ];

    /// <summary>Pasta de instalação do Qira; todas as partes rodam de dentro dela.</summary>
    public static string InstallRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Lenovo", "Lenovo Qira");

    /// <summary>O executável roda da pasta do Qira? Nomes como "LocalAgent" ou "ProcessHub" existem em outros programas.</summary>
    public static bool IsQiraImage(string? imagePath) => IsQiraImage(imagePath, InstallRoot);

    public static bool IsQiraImage(string? imagePath, string root)
        => !string.IsNullOrWhiteSpace(imagePath)
           && imagePath.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Processo que é mesmo do Qira (pelo caminho do executável). Caminho ilegível: não é tratado como Qira.</summary>
    public static bool IsQiraProcess(System.Diagnostics.Process process)
    {
        try { return IsQiraImage(Local.SystemSnapshot.ImagePath((uint)process.Id)); }
        catch { return false; }
    }

    /// <summary>Pega a vez. Devolve null se não conseguiu no prazo (ou se foi cancelado). Liberar com Dispose.</summary>
    public static Task<IDisposable?> AcquireAsync(TimeSpan timeout, CancellationToken ct) => AcquireAsync(LockName, timeout, ct);

    /// <summary>Mesma trava com outro nome (testes).</summary>
    public static async Task<IDisposable?> AcquireAsync(string name, TimeSpan timeout, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return null;
        var acquired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                using var mutex = new Mutex(false, name);
                bool owned;
                // O cancelamento tem precedência mesmo quando ambos os sinais chegaram juntos.
                try { owned = WaitHandle.WaitAny([ct.WaitHandle, mutex], timeout) == 1; }
                catch (AbandonedMutexException) { owned = true; }
                try
                {
                    bool admitted = owned && !ct.IsCancellationRequested;
                    acquired.TrySetResult(admitted);
                    if (admitted) release.Wait();
                }
                finally { if (owned) mutex.ReleaseMutex(); }
            }
            catch (Exception ex) { acquired.TrySetException(ex); }
            finally { release.Dispose(); }
        }) { IsBackground = true, Name = "Vez do Qira" };
        thread.Start();
        if (!await acquired.Task) return null;
        var turn = new Holder(release, thread);
        if (!ct.IsCancellationRequested) return turn;
        turn.Dispose();
        return null;
    }

    private sealed class Holder(ManualResetEventSlim release, Thread thread) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            release.Set();
            thread.Join(2000);
        }
    }

    internal static DateTime? ReadUtc(string path)
    {
        try
        {
            return DateTime.TryParseExact(File.ReadAllText(path).Trim(), "o", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var value) && value.Kind == DateTimeKind.Utc
                && value > DateTime.MinValue ? value : null;
        }
        catch { return null; }
    }

    public static bool Elapsed(DateTime? at, DateTime now, TimeSpan interval)
        => at is { } known && known <= now && now - known >= interval;

    /// <summary>Hora (UTC) do último reinício completo do Qira feito por qualquer um dos dois apps.</summary>
    public static DateTime? LastRestartUtc() => ReadUtc(RestartFile);

    public static bool MarkRestart()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(RestartFile)!); File.WriteAllText(RestartFile, DateTime.UtcNow.ToString("o")); return true; } catch { return false; }
    }
}

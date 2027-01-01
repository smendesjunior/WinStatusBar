using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinStatusBar.Core.Ai;

/// <summary>
/// Qira sob demanda (11/11/2026): o Qira inteiro (núcleo, serviço de modelos, conectores e interface) ocupa de 1,8 a
/// 2,6 GB parado. A barra e as IAs no Codex o abrem no primeiro pedido e o encerram pouco depois da resposta.
/// - Abrir: o núcleo sobe pelo ProcessHub oficial, sem janela (o mesmo comando que antes rodava no início do Windows).
/// - Encerrar: só o Qira aberto por nós (grupo de processos próprio do Windows), com a vez na mão, parado há
///   mais que a espera e sem janela do aplicativo Lenovo à vista. Todas as partes juntas, como no reinício completo:
///   encerrar uma parte só trava o resto (verificado em 08/11/2026).
/// O Qira aberto pela própria pessoa (aplicativo Lenovo) nunca é encerrado aqui.
/// </summary>
public static class QiraLifecycle
{
    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Qira compartilhado");
    private static string OwnedFile => Path.Combine(Folder, "aberto-sob-demanda.txt");
    private static string LastUseFile => Path.Combine(Folder, "ultimo-uso.txt");

    public static string ProcessHubExe => Path.Combine(QiraSharedTurn.InstallRoot, "QTServer", "ProcessHub.exe");

    /// <summary>Partes do Qira em execução agora (quem chama solta com Dispose).</summary>
    public static List<Process> Parts()
    {
        var list = new List<Process>();
        foreach (var name in QiraSharedTurn.ProcessNames)
            foreach (var p in Process.GetProcessesByName(name))
            {
                if (QiraSharedTurn.IsQiraProcess(p)) list.Add(p); else p.Dispose();
            }
        return list;
    }

    public static bool AnyRunning()
    {
        var parts = Parts();
        foreach (var p in parts) p.Dispose();
        return parts.Count > 0;
    }

    /// <summary>Marca um uso agora: a contagem para encerrar recomeça (vale para a barra e para as IAs no Codex).</summary>
    public static void MarkUse()
    {
        try { Directory.CreateDirectory(Folder); File.WriteAllText(LastUseFile, DateTime.UtcNow.ToString("o")); } catch { }
    }

    public static DateTime? LastUseUtc() => QiraSharedTurn.ReadUtc(LastUseFile);

    // O grupo é criado exclusivamente para esta abertura. Nomes, PIDs isolados e o carimbo das
    // versões anteriores não autorizam encerrar processos. O grupo não encerra nada ao fechar.
    private static SafeFileHandle? _session;
    private const string Prefix = @"Local\WinStatusBar.Qira.";
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr security, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle OpenJobObject(uint access, bool inherit, string name);
    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
    [DllImport("kernel32.dll")]
    private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, out bool member);

    internal static string? GroupName(string? persisted)
        => Guid.TryParseExact(persisted, "N", out var id) && id != Guid.Empty ? Prefix + id.ToString("N") : null;

    private static SafeFileHandle? OpenGroup()
    {
        try
        {
            if (GroupName(File.ReadAllText(OwnedFile)) is not { } name) return null;
            var group = OpenJobObject(0x0001 | 0x0004, false, name); // ASSIGN_PROCESS | QUERY
            if (!group.IsInvalid) return group;
            group.Dispose();
        }
        catch { }
        return null;
    }

    public static bool Owned
    {
        get
        {
            using var group = OpenGroup();
            if (group is null) return false;
            var parts = Parts();
            try { return parts.Any(p => Member(group, p)); }
            finally { foreach (var p in parts) p.Dispose(); }
        }
    }

    private static bool Member(SafeFileHandle group, Process p)
    {
        try { return IsProcessInJob(p.SafeHandle, group, out var member) && member && !p.HasExited; }
        catch { return false; }
    }

    public static bool IsOwnedPart(Process p)
    {
        using var group = OpenGroup();
        return group is not null && Member(group, p);
    }

    // Só associa o handle devolvido pela criação. Se um descendente nasceu antes da associação,
    // a conferência de todos os membros recusa a gestão do conjunto inteiro.
    public static Process StartPart(ProcessStartInfo psi, Action<string> log, CancellationToken ct, bool newGroup = false)
    {
        ct.ThrowIfCancellationRequested();
        if (newGroup)
        {
            if (AnyRunning()) throw new InvalidOperationException("Há outra instância do Qira em execução.");
            string id = Guid.NewGuid().ToString("N");
            var session = CreateJobObject(IntPtr.Zero, Prefix + id);
            if (session.IsInvalid || Marshal.GetLastWin32Error() == 183)
            {
                session.Dispose();
                throw new InvalidOperationException("Não foi possível reservar o grupo do Qira.");
            }
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(OwnedFile, id);
                Interlocked.Exchange(ref _session, session)?.Dispose();
            }
            catch { session.Dispose(); throw; }
        }
        using var group = OpenGroup();
        ct.ThrowIfCancellationRequested();
        var process = Process.Start(psi) ?? throw new InvalidOperationException("Não foi possível iniciar o Qira.");
        if (group is null || !AssignProcessToJobObject(group, process.SafeHandle))
            log("Qira: processo sem vínculo confirmado. Encerramento automático indisponível.");
        return process;
    }

    public static async Task<bool> EnsureNucleusAsync(Action<string> log, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(ProcessHubExe) || AnyRunning()) return false;
        string conhost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe");
        var psi = new ProcessStartInfo(conhost) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(ProcessHubExe)! };
        psi.ArgumentList.Add("--headless");
        psi.ArgumentList.Add(ProcessHubExe);
        psi.ArgumentList.Add("-AutoStart");
        using var host = StartPart(psi, log, ct, newGroup: true);
        MarkUse();
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(15))
        {
            ct.ThrowIfCancellationRequested();
            var parts = Parts();
            try
            {
                if (parts.Any(p => p.ProcessName.Equals("LenovoQiraCore", StringComparison.OrdinalIgnoreCase) && IsOwnedPart(p)))
                {
                    log("Qira: núcleo iniciado sob demanda");
                    return true;
                }
            }
            finally { foreach (var p in parts) p.Dispose(); }
            await Task.Delay(300, ct);
        }
        log("Qira: abertura do núcleo não confirmada. Instâncias sem vínculo não serão gerenciadas.");
        return false;
    }

    public static async Task<bool> StopIfIdleAsync(TimeSpan grace, Action<string> log)
    {
        if (!QiraSharedTurn.Elapsed(LastUseUtc(), DateTime.UtcNow, grace)) return false;
        using var turn = await QiraSharedTurn.AcquireAsync(TimeSpan.Zero, CancellationToken.None);
        if (turn is null || !QiraSharedTurn.Elapsed(LastUseUtc(), DateTime.UtcNow, grace)) return false;
        return await StopOwnedAsync(log);
    }

    internal static bool CanManage(IReadOnlyList<bool> verified, bool visible)
        => !visible && verified.Count > 0 && verified.All(known => known);

    // Sempre com a vez compartilhada. Nunca tenta encerrar os processos que apareceram depois
    // da conferência. A repetição examina o grupo e as janelas de novo.
    public static async Task<bool> StopOwnedAsync(Action<string> log)
    {
        using var group = OpenGroup();
        var parts = Parts();
        try
        {
            if (group is null || !CanManage(parts.Select(p => Member(group, p)).ToArray(),
                    HasVisibleAppWindow(parts.Where(p => p.ProcessName.Equals("QuantumAI.Hub", StringComparison.OrdinalIgnoreCase))
                        .Select(p => p.Id).ToHashSet())))
            {
                log("Qira: janela em uso ou vínculo de processo não confirmado. Nenhum encerramento solicitado.");
                return false;
            }
            foreach (var p in parts)
            {
                try { if (Member(group, p)) p.Kill(); }
                catch { log($"Qira: encerramento pendente para o processo {p.Id}."); }
            }
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var results = await Task.WhenAll(parts.Select(async p =>
            {
                try { await p.WaitForExitAsync(deadline.Token); return p.HasExited; }
                catch { return false; }
            }));
            int confirmed = results.Count(done => done);
            if (confirmed != parts.Count || AnyRunning())
            {
                log($"Qira: encerramento parcial ou pendente ({confirmed}/{parts.Count} saídas confirmadas).");
                return false;
            }
            try { File.Delete(OwnedFile); } catch { }
            Interlocked.Exchange(ref _session, null)?.Dispose();
            log($"Qira: saída confirmada de {confirmed} processos.");
            return true;
        }
        finally { foreach (var p in parts) p.Dispose(); }
    }

    /// <summary>Janela principal do aplicativo (grande ou minimizada): as pequenas (barrinha, bolha) a barra já esconde.</summary>
    internal static bool IsAppWindow(int width, int height, bool minimized) => minimized || (height >= 360 && width >= 420);

    private static bool HasVisibleAppWindow(HashSet<int> hubPids)
    {
        if (hubPids.Count == 0) return false;
        bool found = false;
        try
        {
            if (!EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint owner);
                if (!hubPids.Contains((int)owner) || !IsWindowVisible(h)) return true;
                if (!GetWindowRect(h, out var r)) return false;
                if (IsAppWindow(r.Right - r.Left, r.Bottom - r.Top, IsIconic(h))) { found = true; return false; }
                return true;
            }, IntPtr.Zero)) return true;
        }
        catch { return true; }
        return found;
    }

    private delegate bool EnumProc(IntPtr h, IntPtr p);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr p);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
}

using Microsoft.Win32.SafeHandles;
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WinStatusBar.Core.Ai.Codex.ApiResume;

/// <summary>Processo iniciado pela barra: pid e horário de criação (protege contra pid reaproveitado).</summary>
public sealed record DetachedStart(int Pid, DateTimeOffset CreatedAt);

/// <summary>
/// Inicia o codex.exe sem janela e destacado da barra: entrada vazia (NUL) e saídas em ARQUIVOS (com um canal ligado à barra,
/// o Codex quebraria na próxima escrita depois de a barra fechar ou atualizar). Só esses 3 identificadores são herdados.
/// O filho não é aberto como grupo novo, para o Ctrl+C funcionar. O ambiente do filho é o da barra menos o GEMINI_API_KEY e mais o
/// CODEX_API_KEY, montado num bloco que é zerado logo depois do início; a barra nunca põe a chave no próprio ambiente.
/// </summary>
public static class DetachedProcess
{
    public static IReadOnlyDictionary<string, string?> ResumeEnvironment(string apiKey) =>
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["GEMINI_API_KEY"] = null, ["CODEX_API_KEY"] = apiKey };

    /// <summary>Só o codex.exe é aceito: passar pelo codex.cmd estragaria as aspas das pastas do OneDrive e o Ctrl+C.</summary>
    public static string? RequireCodexExe(string? found) =>
        found is not null && Path.GetFileName(found).Equals("codex.exe", StringComparison.OrdinalIgnoreCase) ? found : null;

    public static DetachedStart Start(string exe, IReadOnlyList<string> args, string workingDir, string stdoutFile, string stderrFile,
        IReadOnlyDictionary<string, string?> envChanges, Action<DetachedStart>? beforeRun = null)
    {
        char[] env = EnvironmentBlock(Environment.GetEnvironmentVariables(), envChanges);
        var envHandle = GCHandle.Alloc(env, GCHandleType.Pinned);
        IntPtr nul = IntPtr.Zero, outFile = IntPtr.Zero, errFile = IntPtr.Zero, attributes = IntPtr.Zero, handleList = IntPtr.Zero;
        var pi = default(ProcessInformation);
        try
        {
            nul = OpenInheritable("NUL", GenericRead, OpenExisting);
            outFile = OpenInheritable(stdoutFile, GenericWrite, CreateAlways);
            errFile = OpenInheritable(stderrFile, GenericWrite, CreateAlways);

            // Lista explícita de handles herdados: só a entrada vazia e os dois arquivos.
            handleList = Marshal.AllocHGlobal(IntPtr.Size * 3);
            Marshal.WriteIntPtr(handleList, 0, nul);
            Marshal.WriteIntPtr(handleList, IntPtr.Size, outFile);
            Marshal.WriteIntPtr(handleList, IntPtr.Size * 2, errFile);
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attributes = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributeHandleList, handleList, (IntPtr)(IntPtr.Size * 3), IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var si = new StartupInfoEx();
            si.StartupInfo.cb = Marshal.SizeOf<StartupInfoEx>();
            si.StartupInfo.dwFlags = StartfUseStdHandles;
            si.StartupInfo.hStdInput = nul;
            si.StartupInfo.hStdOutput = outFile;
            si.StartupInfo.hStdError = errFile;
            si.lpAttributeList = attributes;

            // O filho herda a marca "ignorar Ctrl+C" de quem o inicia (ex.: um terminal ou executor de testes que a ligou);
            // com ela, o Parar não chegaria. A barra não tem console, então liberar o Ctrl+C aqui não a expõe a nada.
            SetConsoleCtrlHandler(IntPtr.Zero, false);
            uint flags = CreateSuspended | CreateNoWindow | CreateUnicodeEnvironment | ExtendedStartupInfoPresent;
            string commandLine = WindowsCommandLine.Join(exe, args);
            bool ok = CreateProcessW(exe, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, true, flags | CreateBreakawayFromJob,
                envHandle.AddrOfPinnedObject(), workingDir, ref si, out pi);
            int error = ok ? 0 : Marshal.GetLastWin32Error();
            if (!ok && error == 5 && beforeRun is null) // só utilitários sem continuação paga podem herdar o grupo
            {
                ok = CreateProcessW(exe, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, true, flags,
                    envHandle.AddrOfPinnedObject(), workingDir, ref si, out pi);
                error = ok ? 0 : Marshal.GetLastWin32Error();
            }
            if (!ok) throw new Win32Exception(error); // a mensagem do Windows nunca leva o ambiente
            try
            {
                if (!GetProcessTimes(pi.hProcess, out long creation, out _, out _, out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                var started = new DetachedStart(pi.dwProcessId, DateTimeOffset.FromFileTime(creation));
                if (beforeRun != null)
                {
                    bool queried = IsProcessInJob(pi.hProcess, IntPtr.Zero, out bool attached);
                    if (!Detached(queried, attached) || Inspect(pi.hProcess, started.CreatedAt, exe) != ProcessIdentity.Same)
                        throw new IOException("Não foi possível confirmar que o Codex pode rodar separado da barra.");
                    beforeRun(started);
                }
                if (ResumeThread(pi.hThread) == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
                return started;
            }
            catch
            {
                // Ainda suspenso, sem código do Codex em execução. Nunca matar um worker já liberado.
                TerminateProcess(pi.hProcess, 1);
                throw;
            }
        }
        finally
        {
            Array.Clear(env);
            envHandle.Free();
            if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            foreach (var h in new[] { nul, outFile, errFile })
                if (h != IntPtr.Zero && h != InvalidHandle) CloseHandle(h);
            if (attributes != IntPtr.Zero) { DeleteProcThreadAttributeList(attributes); Marshal.FreeHGlobal(attributes); }
            if (handleList != IntPtr.Zero) Marshal.FreeHGlobal(handleList);
        }
    }

    internal static bool Detached(bool queried, bool attached) => queried && !attached;

    public static bool IsSame(int pid, DateTimeOffset createdAt, string image = "codex.exe") =>
        Inspect(pid, createdAt, image) == ProcessIdentity.Same;

    internal static SafeProcessHandle OpenForQuery(int pid) =>
        OpenProcess(ProcessQueryLimitedInformation | Synchronize, false, pid);

    public static ProcessIdentity Inspect(int pid, DateTimeOffset createdAt, string image)
    {
        if (pid <= 0) return ProcessIdentity.Unknown;
        using var held = OpenForQuery(pid);
        if (held.IsInvalid) return Marshal.GetLastWin32Error() == 87 ? ProcessIdentity.Gone : ProcessIdentity.Unknown;
        return Inspect(held.DangerousGetHandle(), createdAt, image);
    }

    internal static ProcessIdentity Inspect(IntPtr process, DateTimeOffset createdAt, string image)
    {
        var wait = WaitForSingleObject(process, 0);
        if (wait == 0) return ProcessIdentity.Gone;
        if (wait != 258 || !GetProcessTimes(process, out long creation, out _, out _, out _)) return ProcessIdentity.Unknown;
        if (creation != createdAt.ToFileTime()) return ProcessIdentity.Gone;
        var name = new StringBuilder(32768);
        int len = name.Capacity;
        if (!QueryFullProcessImageNameW(process, 0, name, ref len)) return ProcessIdentity.Unknown;
        var found = Path.IsPathFullyQualified(image) ? name.ToString() : Path.GetFileName(name.ToString());
        return string.Equals(found, image, StringComparison.OrdinalIgnoreCase) ? ProcessIdentity.Same : ProcessIdentity.Unknown;
    }

    /// <summary>Espera o processo terminar; volta na hora se ele já não for o mesmo.</summary>
    public static async Task WaitForExitAsync(int pid, DateTimeOffset createdAt, string image, CancellationToken ct)
    {
        while (IsSame(pid, createdAt, image)) await Task.Delay(500, ct).ConfigureAwait(false);
    }

    /// <summary>Encerra o processo e os filhos, só depois de conferir que é o mesmo processo. Nunca é chamado sozinho pela barra.</summary>
    public static bool KillTree(int pid, DateTimeOffset createdAt, string image = "codex.exe")
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            // A mesma instância mantém o handle aberto até terminar o sinal.
            if (Inspect(p.SafeHandle.DangerousGetHandle(), createdAt, image) != ProcessIdentity.Same) return false;
            p.Kill(entireProcessTree: true);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Bloco de ambiente Unicode ("K=V\0…\0\0"), ordenado sem diferenciar maiúsculas; null nas mudanças remove a variável.</summary>
    internal static char[] EnvironmentBlock(IDictionary current, IReadOnlyDictionary<string, string?> changes)
    {
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry e in current)
            if (e.Key is string k && k.Length > 0 && e.Value is string v) vars[k] = v;
        foreach (var (k, v) in changes)
        {
            if (v is null) vars.Remove(k);
            else vars[k] = v;
        }
        var sb = new StringBuilder();
        foreach (var (k, v) in vars) sb.Append(k).Append('=').Append(v).Append('\0');
        sb.Append('\0');
        var block = new char[sb.Length];
        sb.CopyTo(0, block, 0, sb.Length);
        sb.Clear();
        return block;
    }

    private static IntPtr OpenInheritable(string path, uint access, uint disposition)
    {
        var sa = new SecurityAttributes { nLength = Marshal.SizeOf<SecurityAttributes>(), bInheritHandle = true };
        IntPtr h = CreateFileW(path, access, FileShareRead | FileShareWrite | FileShareDelete, ref sa, disposition, FileAttributeNormal, IntPtr.Zero);
        if (h == InvalidHandle) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Não foi possível abrir {Path.GetFileName(path)}.");
        return h;
    }

    // ---------------- Win32 ----------------
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    private const uint FileShareRead = 1, FileShareWrite = 2, FileShareDelete = 4;
    private const uint OpenExisting = 3, CreateAlways = 2, FileAttributeNormal = 0x80;
    private const uint CreateSuspended = 0x4;
    private const uint CreateNoWindow = 0x08000000, CreateUnicodeEnvironment = 0x400, ExtendedStartupInfoPresent = 0x80000, CreateBreakawayFromJob = 0x01000000;
    private const int StartfUseStdHandles = 0x100;
    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int Synchronize = 0x00100000;
    private static readonly IntPtr ProcThreadAttributeHandleList = (IntPtr)0x20002;
    private static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int nLength; public IntPtr lpSecurityDescriptor; [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb; public string? lpReserved; public string? lpDesktop; public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx { public StartupInfo StartupInfo; public IntPtr lpAttributeList; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? app, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string? currentDirectory, ref StartupInfoEx startupInfo, out ProcessInformation info);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, ref SecurityAttributes sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
}

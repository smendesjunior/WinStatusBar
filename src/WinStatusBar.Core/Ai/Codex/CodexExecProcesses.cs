using System.Management;
using System.Runtime.InteropServices;

namespace WinStatusBar.Core.Ai.Codex;

/// <summary>
/// Processos <c>codex exec</c> em execução. Cada execução do <c>codex exec</c> é um processo único:
/// se ele terminou sem gravar o fim do turno no rollout, a tarefa ficou órfã.
/// </summary>
internal static class CodexExecProcesses
{
    internal sealed record Run(int Pid, DateTimeOffset StartedAt, string? ThreadId);

    /// <summary>Somente a identidade do processo e da retomada, sem guardar a linha de comando.</summary>
    public static IReadOnlyList<Run>? Snapshot()
    {
        try
        {
            var list = new List<Run>();
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine, CreationDate FROM Win32_Process WHERE Name='codex.exe' OR Name='node.exe'");
            using var results = searcher.Get();
            foreach (ManagementBaseObject process in results)
                using (process)
                {
                    if (process["CommandLine"] is not string command) return null;
                    if (!IsExecCommandLine(command)) continue;
                    if (process["CreationDate"] is not string created || process["ProcessId"] is not uint pid) return null;
                    list.Add(Describe((int)pid, new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(created)), command));
                }
            return list;
        }
        catch { return null; }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CommandLineToArgvW(string command, out int count);

    internal static Run Describe(int pid, DateTimeOffset startedAt, string command)
    {
        // "exec ... resume <uuid>" identifica a conversa. Nunca interpretar o próprio prompt como opções.
        var args = CommandLineToArgvW(command, out int count);
        if (args == IntPtr.Zero) return new(pid, startedAt, null);
        try
        {
            bool exec = false;
            string? Arg(int i) => Marshal.PtrToStringUni(Marshal.ReadIntPtr(args, i * IntPtr.Size));
            for (int i = 1; i < count; i++)
            {
                var arg = Arg(i);
                if (arg == "--") break;
                if (arg == "exec") exec = true;
                if (exec && arg == "resume" && i + 1 < count && Guid.TryParse(Arg(i + 1), out var id))
                    return new(pid, startedAt, id.ToString());
            }
            return new(pid, startedAt, null);
        }
        finally { Marshal.FreeHGlobal(args); }
    }

    /// <summary>Linha de comando do subcomando <c>exec</c> do Codex (não confunde com <c>exec-server</c> nem <c>app-server</c>).</summary>
    internal static bool IsExecCommandLine(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine) || commandLine.IndexOf("codex", StringComparison.OrdinalIgnoreCase) < 0) return false;
        foreach (var raw in commandLine.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            if (raw.Trim('"').Equals("exec", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

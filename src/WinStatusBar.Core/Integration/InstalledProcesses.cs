using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinStatusBar.Core.Integration;

/// <summary>Encerramento por instalação, na sessão e na conta do instalador.</summary>
public static class InstalledProcesses
{
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    public static string ExitEvent(string prefix, string executable)
    {
        string path = Path.GetFullPath(executable).ToUpperInvariant();
        return prefix + "." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
    }

    internal static bool IsTarget(string? path, int session, string? owner, string executable, int ourSession, string sid) =>
        session == ourSession && owner == sid && string.Equals(path, executable, StringComparison.OrdinalIgnoreCase);

    public static bool Running(string executable)
    {
        var targets = Find(executable, out _);
        foreach (var p in targets) p.Dispose();
        return targets.Count > 0;
    }

    public static void Stop(string executable, string eventPrefix, TimeSpan grace)
    {
        var targets = Find(executable, out bool isolated);
        if (targets.Count == 0) return;
        try
        {
            // Compatibilidade com versões sem evento por caminho, somente sem outro processo homônimo na sessão.
            if (!Signal(ExitEvent(eventPrefix, executable)) && isolated) Signal(eventPrefix);
            var timer = Stopwatch.StartNew();
            foreach (var p in targets)
            {
                int remaining = Math.Max(0, (int)(grace - timer.Elapsed).TotalMilliseconds);
                if (!p.WaitForExit(remaining)) StopAndVerify(p.Kill, () => p.WaitForExit(3000), () => p.HasExited);
            }
            if (Running(executable)) throw new InvalidOperationException("O programa voltou a abrir. Feche a barra e tente de novo.");
        }
        finally { foreach (var p in targets) p.Dispose(); }
    }

    private static bool Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var signal)) return false;
        using (signal) return signal.Set();
    }

    internal static void StopAndVerify(Action kill, Func<bool> wait, Func<bool> exited)
    {
        try
        {
            if (exited()) return;
            kill();
            if (wait()) return;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            if (exited()) return;
            throw new InvalidOperationException("O Windows não permitiu encerrar o programa. Feche-o e tente de novo.", ex);
        }
        if (!exited()) throw new InvalidOperationException("O programa ainda não encerrou. Feche-o e tente de novo.");
    }

    private static List<Process> Find(string executable, out bool isolated)
    {
        using var self = Process.GetCurrentProcess();
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User!.Value;
        var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
        var own = new List<Process>();
        isolated = true;
        try
        {
            foreach (var p in candidates)
            {
                try
                {
                    if (p.SessionId != self.SessionId) continue;
                    string? path = p.MainModule?.FileName;
                    if (path is null) throw new InvalidOperationException("Não foi possível identificar um processo da barra.");
                    if (!path.Equals(executable, StringComparison.OrdinalIgnoreCase)) { isolated = false; continue; }
                    if (!OpenProcessToken(p.SafeHandle, 0x0008 /* TOKEN_QUERY */, out var token))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    using (token)
                    using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
                    {
                        if (IsTarget(path, p.SessionId, owner.User?.Value, executable, self.SessionId, sid)) own.Add(p);
                        else isolated = false;
                    }
                }
                catch (Exception ex) when ((ex is Win32Exception or InvalidOperationException) && p.HasExited) { }
            }
            return own;
        }
        catch
        {
            own.Clear();
            throw;
        }
        finally { foreach (var p in candidates) if (!own.Contains(p)) p.Dispose(); }
    }
}

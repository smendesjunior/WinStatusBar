using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using WinStatusBar.Core.Ai.Local;

namespace WinStatusBar.Services;

internal sealed record ProcessIdentity(uint Pid, long Created, string ImagePath, string Owner, uint Session, bool Critical = false);
internal sealed record RunningWindow(nint Hwnd, uint Thread, ProcessIdentity? Owner, ProcessIdentity? Target);
internal sealed record AppProcess(uint Pid, string Label, long WorkingSet, ProcessIdentity? Identity, long? CpuTicks, bool HasWindow);

internal sealed record AppGroup(AppProcess Root, string Name, string? IconSource, IReadOnlyList<AppProcess> Processes, IReadOnlyList<RunningWindow> Windows)
{
    public string Key => $"{Root.Pid}:{Root.Identity?.Created}:{Name}";
    public bool CanClose => Windows.Any(RunningApps.CanClose);
    public bool CanForce => RunningApps.CanForce(Root);
}

/// <summary>Resultado da pesquisa para um executável, usuário e sessão.</summary>
internal sealed record ProcessGroup(string Image, string Name, string? IconSource, IReadOnlyList<AppProcess> Processes, bool HasWindow, bool Critical);

internal interface IEndProcess : IDisposable
{
    ProcessIdentity Identity { get; }
    bool Terminate();
}

/// <summary>
/// Lista os aplicativos com janelas visíveis (mesmos critérios da aba Processos › Aplicativos do Gerenciador de Tarefas):
/// janelas de nível superior visíveis, sem dono, não ocultas pelo DWM e que não sejam janelas de ferramenta.
/// Apps UWP hospedados pelo ApplicationFrameHost são atribuídos ao processo real do app.
/// </summary>
internal static class RunningApps
{
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal) { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };
    /// <summary>Encerramento forçado nunca é oferecido: o shell e o host de apps UWP afetariam outras janelas.</summary>
    // Nomes sem ".exe": é assim que SystemSnapshot.ReadProcesses os devolve.
    private static readonly HashSet<string> ProtectedImages = new(StringComparer.OrdinalIgnoreCase)
        { "explorer", "ApplicationFrameHost", "dwm", "sihost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "TextInputHost" };
    private static readonly HashSet<string> HiddenImages = new(StringComparer.OrdinalIgnoreCase)
        { "TextInputHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "LockApp" };
    private static readonly Dictionary<string, string> Descriptions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Processos essenciais do Windows: aparecem na pesquisa, mas sem o botão de encerrar.</summary>
    private static readonly HashSet<string> CriticalImages = new(StringComparer.OrdinalIgnoreCase)
        { "System", "[System Process]", "Idle", "Registry", "Secure System", "smss", "csrss", "wininit", "winlogon",
          "services", "lsass", "LsaIso", "svchost", "fontdrvhost", "Memory Compression", "dwm", "explorer",
          "sihost", "ctfmon", "spoolsv", "MsMpEng", "NisSrv", "SecurityHealthService", "audiodg", "conhost" };

    // O Toolhelp não distingue PIDs reciclados. Congele a identidade e a CPU na mesma leitura
    // e recuse processos que nasceram depois do início da captura ou cujo executável mudou.
    private sealed class Snapshot
    {
        private readonly long _started = DateTime.UtcNow.ToFileTimeUtc();
        public readonly Dictionary<uint, ProcInfo> Processes = SystemSnapshot.ReadProcesses();
        private readonly Dictionary<uint, (ProcessIdentity? Id, long? Cpu, long Memory)> _samples = new();

        public ProcessIdentity? Identity(uint pid)
        {
            if (_samples.TryGetValue(pid, out var sample)) return sample.Id;
            if (Processes.TryGetValue(pid, out var info))
            {
                using var handle = OpenProcess(QueryLimited, false, pid);
                if (ReadIdentity(handle, pid, out long cpu) is { } id && id.Created <= _started
                    && Path.GetFileNameWithoutExtension(id.ImagePath).Equals(info.Name, StringComparison.OrdinalIgnoreCase))
                {
                    uint size = (uint)Marshal.SizeOf<ProcessMemoryCounters>();
                    long memory = K32GetProcessMemoryInfo(handle, out var counters, size) ? (long)counters.WorkingSetSize : 0;
                    sample = (id, cpu, memory);
                }
            }
            _samples[pid] = sample;
            return sample.Id;
        }

        public AppProcess Member(uint pid, string? title)
        {
            var id = Identity(pid);
            var sample = _samples[pid];
            return new(pid, title ?? Processes[pid].Name, sample.Memory, id, sample.Cpu, title is not null);
        }
    }

    internal static bool SameTreeMember(ProcessIdentity? parent, ProcessIdentity? child)
        => parent is not null && child is not null && parent.Pid != child.Pid && parent.Created < child.Created
           && parent.Owner == child.Owner && parent.Session == child.Session
           && parent.ImagePath == child.ImagePath;

    public static List<AppGroup> Capture()
    {
        var snapshot = new Snapshot();
        var procs = snapshot.Processes;
        uint self = (uint)Environment.ProcessId;
        var windowsByPid = new Dictionary<uint, List<(RunningWindow Window, string Title)>>();
        EnumWindows((hwnd, _) =>
        {
            uint thread = GetWindowThreadProcessId(hwnd, out uint owner);
            if (thread == 0 || !IsAppWindow(hwnd, out string title)) return true;
            uint pid = owner;
            if (ClassOf(hwnd) == "ApplicationFrameWindow")
            {
                pid = HostedAppPid(hwnd, owner);
                if (pid == owner) return true;
            }
            if (pid == 0 || pid == self || !procs.TryGetValue(pid, out var process) || HiddenImages.Contains(process.Name)) return true;
            var window = new RunningWindow(hwnd, thread, snapshot.Identity(owner), snapshot.Identity(pid));
            if (!windowsByPid.TryGetValue(pid, out var list)) windowsByPid[pid] = list = new();
            list.Add((window, title));
            return true;
        }, IntPtr.Zero);

        // Só siga vínculos verificáveis entre instâncias do mesmo executável. Um programa aberto
        // por outro (mesmo em segundo plano) continua sendo uma tarefa independente na pesquisa.
        var children = new Dictionary<uint, List<uint>>();
        foreach (var p in procs.Values)
            if (p.ParentPid != p.Pid && p.Pid != self && p.ParentPid != self
                && procs.TryGetValue(p.ParentPid, out var parent)
                && p.Name.Equals(parent.Name, StringComparison.OrdinalIgnoreCase))
                (children.TryGetValue(p.ParentPid, out var l) ? l : children[p.ParentPid] = new()).Add(p.Pid);

        uint RootOf(uint pid)
        {
            while (procs.TryGetValue(pid, out var p) && children.TryGetValue(p.ParentPid, out var kids) && kids.Contains(pid)
                && SameTreeMember(snapshot.Identity(p.ParentPid), snapshot.Identity(pid)))
                pid = p.ParentPid;
            return pid;
        }

        var groups = new List<AppGroup>();
        foreach (var rootWindows in windowsByPid.GroupBy(entry => RootOf(entry.Key)))
        {
            uint root = rootWindows.Key;
            var windows = rootWindows.SelectMany(entry => entry.Value).Select(w => w.Window).DistinctBy(w => w.Hwnd).ToList();
            var members = new List<AppProcess>();
            var stack = new Stack<uint>();
            stack.Push(root);
            while (stack.Count > 0 && members.Count < 500)
            {
                uint pid = stack.Pop();
                members.Add(snapshot.Member(pid, windowsByPid.TryGetValue(pid, out var pw) ? pw[0].Title : null));
                if (!children.TryGetValue(pid, out var kids)) continue;
                foreach (uint k in kids)
                    if (SameTreeMember(snapshot.Identity(pid), snapshot.Identity(k))) stack.Push(k);
            }
            string? path = members[0].Identity?.ImagePath;
            string? aumid = WindowAumid(windows[0].Hwnd);
            bool packaged = path?.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) == true;
            string name = packaged && aumid is not null && AppsFolderName(aumid) is { } display ? display : Describe(path, procs[root].Name);
            groups.Add(new AppGroup(members[0], name, aumid is not null ? @"shell:AppsFolder\" + aumid : path,
                members.OrderByDescending(p => p.HasWindow).ThenByDescending(p => p.WorkingSet).ToList(), windows));
        }
        return groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static List<ProcessGroup> Search(string query)
    {
        query = query.Trim();
        if (query.Length == 0) return [];
        var snapshot = new Snapshot();
        var titles = new Dictionary<uint, string>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsAppWindow(hwnd, out string title)) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (ClassOf(hwnd) == "ApplicationFrameWindow") pid = HostedAppPid(hwnd, pid);
            if (!titles.ContainsKey(pid) || title.Contains(query, StringComparison.CurrentCultureIgnoreCase)) titles[pid] = title;
            return true;
        }, IntPtr.Zero);
        var candidates = snapshot.Processes.Values.Where(p => p.Pid != 0 && p.Pid != Environment.ProcessId).Select(p =>
        {
            string name = Describe(snapshot.Identity(p.Pid)?.ImagePath, p.Name);
            return (p.Name, name, snapshot.Member(p.Pid, titles.GetValueOrDefault(p.Pid)));
        });
        return GroupSearch(candidates, query);
    }

    internal static List<ProcessGroup> GroupSearch(IEnumerable<(string Image, string Name, AppProcess Process)> candidates, string query)
    {
        // Filtre o título antes de agrupar. Quem não tem identidade verificável fica isolado e sem ação.
        bool Match(string s) => s.Contains(query, StringComparison.CurrentCultureIgnoreCase);
        var matches = candidates.Where(p => Match(p.Image) || Match(p.Name) || (p.Process.HasWindow && Match(p.Process.Label)));
        var groups = new List<ProcessGroup>();
        foreach (var image in matches.GroupBy(p => (p.Process.Identity?.ImagePath, p.Process.Identity?.Owner,
            p.Process.Identity?.Session, Unknown: p.Process.Identity is null ? p.Process.Pid : 0)))
        {
            var members = image.Select(p => p.Process).OrderByDescending(p => p.WorkingSet).ToList();
            var first = image.First();
            groups.Add(new ProcessGroup(first.Image, first.Name, image.Key.ImagePath, members,
                members.Any(p => p.HasWindow), !members.Any(CanForce)));
        }
        return groups.OrderByDescending(g => g.Processes.Sum(p => p.WorkingSet)).Take(30).ToList();
    }

    internal static bool CanForce(AppProcess member)
    {
        if (member.Identity is not { Critical: false } id || id.Pid != member.Pid || id.Pid == Environment.ProcessId) return false;
        string image = Path.GetFileNameWithoutExtension(id.ImagePath);
        return !ProtectedImages.Contains(image) && !CriticalImages.Contains(image);
    }

    internal static bool CanClose(RunningWindow window)
    {
        if (window.Owner is not { Critical: false } owner || window.Target is not { Critical: false } target
            || owner.Pid == Environment.ProcessId || target.Pid == Environment.ProcessId) return false;
        // Explorer aceita o pedido de fechar a janela, mas nunca o encerramento forçado do shell.
        string image = Path.GetFileNameWithoutExtension(target.ImagePath);
        return image.Equals("explorer", StringComparison.OrdinalIgnoreCase)
            || (!CriticalImages.Contains(image) && !ProtectedImages.Contains(image));
    }

    /// <summary>Usa o próprio handle verificado para encerrar. Nunca reabre o PID entre validar e agir.</summary>
    public static int ForceEnd(IEnumerable<AppProcess> selected, Func<bool> allowed, Func<uint, IEndProcess?>? open = null)
    {
        open ??= EndProcess.Open;
        int failed = 0;
        foreach (var member in selected)
        {
            if (!CanForce(member) || !allowed()) { failed++; continue; }
            using var handle = open(member.Pid);
            if (handle is null || handle.Identity != member.Identity || !allowed() || !handle.Terminate()) failed++;
        }
        return failed;
    }

    private static ProcessIdentity? CurrentIdentity(uint pid)
    {
        using var handle = OpenProcess(QueryLimited, false, pid);
        return ReadIdentity(handle, pid, out _);
    }

    private static RunningWindow? CurrentWindow(nint hwnd)
    {
        if (!IsAppWindow(hwnd, out _)) return null;
        uint thread = GetWindowThreadProcessId(hwnd, out uint pid);
        if (thread == 0 || CurrentIdentity(pid) is not { } owner) return null;
        var target = owner;
        if (ClassOf(hwnd) == "ApplicationFrameWindow")
        {
            uint child = HostedAppPid(hwnd, pid);
            if (child == pid || CurrentIdentity(child) is not { } hosted) return null;
            target = hosted;
        }
        if (GetWindowThreadProcessId(hwnd, out uint last) != thread || last != pid) return null;
        return new RunningWindow(hwnd, thread, owner, target);
    }

    /// <summary>Fecha como o botão X, conferindo também o app hospedado no caso de janelas UWP.</summary>
    public static int RequestClose(IEnumerable<RunningWindow> windows, Func<bool> allowed,
        Func<nint, RunningWindow?>? read = null, Func<nint, bool>? post = null)
    {
        read ??= CurrentWindow;
        post ??= hwnd => PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        int sent = 0;
        foreach (var window in windows)
            if (CanClose(window) && allowed() && read(window.Hwnd) == window && allowed() && post(window.Hwnd)) sent++;
        return sent;
    }

    public static bool IsRunning(AppGroup app)
        => app.Root.Identity is { } root && CurrentIdentity(root.Pid) == root;

    public static void SwitchTo(AppGroup app)
    {
        if (app.Windows.FirstOrDefault() is not { } window || window != CurrentWindow(window.Hwnd)) return;
        if (IsIconic(window.Hwnd)) ShowWindow(window.Hwnd, SW_RESTORE);
        if (window == CurrentWindow(window.Hwnd)) SetForegroundWindow(window.Hwnd);
    }

    private sealed class EndProcess(SafeProcessHandle handle, ProcessIdentity identity) : IEndProcess
    {
        public ProcessIdentity Identity => identity;

        public static IEndProcess? Open(uint pid)
        {
            var h = OpenProcess(QueryLimited | ProcessTerminate, false, pid);
            if (ReadIdentity(h, pid, out _) is { } id) return new EndProcess(h, id);
            h.Dispose();
            return null;
        }

        public bool Terminate() => IsProcessCritical(handle, out bool critical) && !critical && TerminateProcess(handle, 1);
        public void Dispose() => handle.Dispose();
    }

    private static ProcessIdentity? ReadIdentity(SafeProcessHandle handle, uint pid, out long cpu)
    {
        cpu = 0;
        if (handle.IsInvalid || !GetExitCodeProcess(handle, out uint exitCode) || exitCode != StillActive
            || !GetProcessTimes(handle, out long created, out _, out long kernel, out long user) || created <= 0) return null;
        var path = new StringBuilder(1024);
        int size = path.Capacity;
        if (!QueryFullProcessImageNameW(handle, 0, path, ref size) || !OpenProcessToken(handle, TokenQuery, out var token)) return null;
        using (token)
        {
            if (!GetTokenInformation(token, TokenSessionId, out uint session, sizeof(uint), out _)) return null;
            try
            {
                using var identity = new WindowsIdentity(token.DangerousGetHandle());
                if (identity.User?.Value is not { } owner) return null;
                cpu = kernel + user;
                bool protect = !IsProcessCritical(handle, out bool critical) || critical;
                return new ProcessIdentity(pid, created, path.ToString(), owner, session, protect);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException
                or ArgumentException or System.ComponentModel.Win32Exception) { return null; }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint Size, PageFaultCount;
        public nuint PeakWorkingSetSize, WorkingSetSize, PeakPaged, Paged, PeakNonPaged, NonPaged, PageFile, PeakPageFile;
    }

    private const uint StillActive = 259;
    private const uint QueryLimited = 0x1000, ProcessTerminate = 0x1, TokenQuery = 0x8, TokenSessionId = 12;
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool K32GetProcessMemoryInfo(SafeProcessHandle process, out ProcessMemoryCounters counters, uint length);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(SafeProcessHandle process, uint code);
    [DllImport("kernel32.dll")] private static extern bool IsProcessCritical(SafeProcessHandle process, out bool critical);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref int size);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, uint kind, out uint value, uint length, out uint returned);

    private static string Describe(string? path, string image)
    {
        string fallback = Path.GetFileNameWithoutExtension(image);
        if (string.IsNullOrEmpty(path)) return fallback;
        lock (Descriptions)
        {
            if (Descriptions.TryGetValue(path, out var cached)) return cached;
            string result = fallback;
            try { var d = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); if (!string.IsNullOrEmpty(d)) result = d; } catch { }
            Descriptions[path] = result;
            return result;
        }
    }

    private static bool IsAppWindow(IntPtr hwnd, out string title)
    {
        title = string.Empty;
        if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return false;
        long ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0) return false;
        // Oculta pelo próprio app (UWP suspenso/fechado) não conta; oculta pelo shell (outra área de trabalho virtual) conta,
        // como no Gerenciador de Tarefas.
        if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0 && cloaked != DWM_CLOAKED_SHELL) return false;
        if (ShellClasses.Contains(ClassOf(hwnd))) return false;
        int len = GetWindowTextLengthW(hwnd);
        if (len == 0) return false;
        var sb = new StringBuilder(len + 1);
        GetWindowTextW(hwnd, sb, sb.Capacity);
        title = sb.ToString();
        return title.Length > 0;
    }

    private static string ClassOf(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        return GetClassNameW(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : string.Empty;
    }

    private static uint HostedAppPid(IntPtr frame, uint hostPid)
    {
        uint found = hostPid;
        EnumChildWindows(frame, (child, _) =>
        {
            GetWindowThreadProcessId(child, out uint pid);
            if (pid != hostPid && pid != 0) { found = pid; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>AppUserModelID da janela (ícone igual ao do menu Iniciar, inclusive apps da Store).</summary>
    private static string? WindowAumid(IntPtr hwnd)
    {
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0 || store is null) return null;
            try
            {
                var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
                if (store.GetValue(ref key, out var pv) != 0) return null;
                try { return pv.vt == 31 ? Marshal.PtrToStringUni(pv.p) : null; } finally { PropVariantClear(ref pv); }
            }
            finally { Marshal.ReleaseComObject(store); }
        }
        catch { return null; }
    }

    /// <summary>Nome exibido de um app pelo AppUserModelID (shell:AppsFolder), como no menu Iniciar.</summary>
    private static string? AppsFolderName(string aumid)
    {
        try
        {
            var iid = typeof(IShellItem).GUID;
            if (SHCreateItemFromParsingName(@"shell:AppsFolder\" + aumid, IntPtr.Zero, ref iid, out var item) != 0 || item is null) return null;
            try
            {
                if (item.GetDisplayName(0 /* SIGDN_NORMALDISPLAY */, out var p) != 0 || p == IntPtr.Zero) return null;
                try { var s = Marshal.PtrToStringUni(p); return string.IsNullOrWhiteSpace(s) ? null : s; }
                finally { Marshal.FreeCoTaskMem(p); }
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        catch { return null; }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        int BindToHandler(IntPtr bc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        int GetParent(out IntPtr parent);
        int GetDisplayName(uint sigdn, out IntPtr name);
        int GetAttributes(uint mask, out uint attribs);
        int Compare(IntPtr other, uint hint, out int order);
    }

    // ------------------------------------------------------------------ Win32
    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    private const int GWL_EXSTYLE = -20, DWMWA_CLOAKED = 14, DWM_CLOAKED_SHELL = 2, SW_RESTORE = 9;
    private const uint GW_OWNER = 4, WM_CLOSE = 0x0010;
    private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);

    [StructLayout(LayoutKind.Sequential)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Sequential)] private struct PROPVARIANT { public ushort vt; public ushort r1, r2, r3; public IntPtr p; public IntPtr p2; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint count);
        int GetAt(uint index, out PROPERTYKEY key);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        int Commit();
    }
}

/// <summary>UI da lista: uma confirmação mantém a linha fixa e invalida leituras já em voo.</summary>
internal sealed class AppListState
{
    private volatile object? _confirmation;
    public int Generation { get; private set; }
    public bool IsCurrent(object token) => ReferenceEquals(token, _confirmation);
    public bool CanRender(int generation) => _confirmation is null && generation == Generation;

    public bool Begin(object token)
    {
        if (_confirmation is not null) return false;
        Generation++;
        _confirmation = token;
        return true;
    }

    public void Invalidate()
    {
        _confirmation = null;
        Generation++;
    }
}

/// <summary>Medições de uma leitura. Outra pesquisa não pode substituir os valores desta lista.</summary>
internal sealed class AppCpuSample(Dictionary<ProcessIdentity, double> values)
{
    public double? For(IEnumerable<AppProcess> members)
    {
        double? total = null;
        foreach (var id in members.Select(p => p.Identity).Distinct())
            if (id is not null && values.TryGetValue(id, out var value)) total = (total ?? 0) + value;
        return total;
    }
}

internal sealed class CpuTracker
{
    private Dictionary<ProcessIdentity, (long Cpu, long At)> _last = new();

    // Chamadas serializadas por AppsSection. Tempos do processo e de Stopwatch em unidades distintas.
    public AppCpuSample Sample(IEnumerable<AppProcess> members, long? timestamp = null)
    {
        long now = timestamp ?? Stopwatch.GetTimestamp();
        var current = new Dictionary<ProcessIdentity, (long Cpu, long At)>();
        var results = new Dictionary<ProcessIdentity, double>();
        foreach (var process in members)
        {
            if (process.Identity is not { } id || process.CpuTicks is not { } ticks || !current.TryAdd(id, (ticks, now))) continue;
            if (_last.TryGetValue(id, out var prev) && now > prev.At && ticks >= prev.Cpu)
            {
                double elapsed = (now - prev.At) / (double)Stopwatch.Frequency;
                results[id] = Math.Clamp(TimeSpan.FromTicks(ticks - prev.Cpu).TotalSeconds / elapsed / Environment.ProcessorCount * 100, 0, 100);
            }
        }
        _last = current;
        return new AppCpuSample(results);
    }

    public static string Text(double? percent) => percent is not double v ? "—" : v < 0.1 ? "0%" : v < 10 ? $"{v:0.0}%" : $"{v:0}%";
}

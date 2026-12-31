using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static WinStatusBar.Interop.Win32;

namespace WinStatusBar.Interop;

internal static class WindowLifetime
{
    public static bool ReleasesAppBar(uint message, nint wParam) =>
        message == WM_DESTROY || (message == WM_ENDSESSION && wParam != 0);

    // null indica uma leitura incompleta. Nenhuma decisão de fechar barras usa esse resultado.
    public static List<string>? Wanted(IReadOnlyList<MonitorInfo> monitors, bool all)
    {
        if (monitors.Count == 0) return null;
        return all ? monitors.Select(m => m.Device).Distinct().ToList()
            : [(monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0]).Device];
    }

    public static bool CloakConfirmed(bool on, int status, int? flags) =>
        status >= 0 && flags is int mask && (on ? (mask & 1) != 0 : mask == 0);

    // INFINITE indica caret permanente. Zero é falha de consulta.
    public static int CaretInterval(uint value) => value switch
    {
        uint.MaxValue => 0,
        0 => 530,
        _ => (int)Math.Min(value, int.MaxValue),
    };
}

/// <summary>Uma abertura possui seus próprios callbacks, inclusive se nenhum frame chegar.</summary>
internal sealed class PanelOpening
{
    private int _generation;
    private bool _open, _revealed;
    public Action? Cleanup { private get; set; }
    public int Token => _generation;
    public int Begin()
    {
        End();
        _open = true;
        _revealed = false;
        return Token;
    }
    public bool Current(int token) => _open && token == Token;
    public static bool CanReveal(bool ready, long milliseconds) => ready || milliseconds >= 750;
    public bool TryReveal(int token)
    {
        if (!Current(token) || _revealed) return false;
        _revealed = true;
        FinishWaiting();
        return true;
    }
    private void FinishWaiting()
    {
        var cleanup = Cleanup;
        Cleanup = null;
        cleanup?.Invoke();
    }
    public void End()
    {
        _open = false;
        _generation++;
        FinishWaiting();
    }
}

/// <summary>O HWND pode ser reciclado. Recusa a associação se não for possível identificar o processo.</summary>
internal readonly record struct WindowOwner(nint Handle, uint Process, uint Thread, long Created)
{
    public bool CanRestore(nint panel, nint foreground, WindowOwner current) =>
        Handle != 0 && Handle != panel && panel == foreground && this == current;

    public static WindowOwner Read(nint handle)
    {
        if (handle == 0) return default;
        uint thread = GetWindowThreadProcessId(handle, out var pid);
        if (thread == 0 || pid == 0) return default;
        using var process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (process.IsInvalid || !GetProcessTimes(process, out long created, out _, out _, out _)) return default;
        return GetWindowThreadProcessId(handle, out var owner) == thread && pid == owner
            ? new(handle, pid, thread, created) : default;
    }

    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle handle, out long created, out long end, out long kernel, out long user);
}

/// <summary>A mesma geometria de evento serve para todas as barras.</summary>
internal readonly record struct DisplayChange(uint Event, nint Handle, RECT? Bounds, RECT? Previous)
{
    public bool Affects(RECT screen) => Intersects(Bounds, screen) || Intersects(Previous, screen);
    private static bool Intersects(RECT? bounds, RECT screen) => bounds is { } r &&
        r.Right > screen.Left && r.Left < screen.Right && r.Bottom > screen.Top && r.Top < screen.Bottom;
}

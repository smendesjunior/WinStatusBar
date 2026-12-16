using System.Runtime.InteropServices;

namespace WinStatusBar.Core.QuickActions;

/// <summary>Consulta a seleção do Explorador sem ativar a janela nem usar a área de transferência.</summary>
internal static class SelectionExplorer
{
    internal static QuickTarget Capture(QuickTarget t)
    {
        if (t.Files.Length != 0 || t.App != "explorer" || !SameWindow(t)) return t;
        try
        {
            nint tab = VisibleTab(t.Window);
            dynamic windows = new ShellWindows();
            object? active = null;
            for (int i = 0, count = windows.Count; i < count; i++)
            {
                dynamic? window = windows.Item(i);
                if (window is null || (long)window.HWND != t.Window.ToInt64()) continue;
                // No Windows 11 várias abas compartilham o mesmo HWND de nível superior.
                // No Windows 10, sem abas, só aceitamos um único resultado para o HWND.
                if (tab != 0 && BrowserWindow((IServiceProvider)window) != tab) continue;
                if (active is not null) return t;
                active = window;
            }
            if (active is null) return t;

            dynamic selected = ((dynamic)active).Document.SelectedItems();
            int total = selected.Count;
            if (total == 0) return t;
            var files = new string[total];
            for (int i = 0; i < total; i++)
            {
                dynamic item = selected.Item(i);
                if (!(bool)item.IsFileSystem) return t;
                files[i] = item.Path;
            }
            if (!SameWindow(t) || tab != VisibleTab(t.Window)) return t;
            return WithSelection(t, tab, files);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or
            Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // O Explorador pode fechar uma aba ou trocar de pasta durante a consulta.
            return t;
        }
    }

    internal static QuickTarget WithSelection(QuickTarget t, nint tab, string[] files)
    {
        // Recusar a seleção inteira é preferível a executar uma operação em parte dela.
        if (files.Length == 0 || files.Any(p => string.IsNullOrWhiteSpace(p) || !Path.IsPathFullyQualified(p)
            || (!File.Exists(p) && !Directory.Exists(p)))) return t;
        string summary = files.Length == 1 ? Path.GetFileName(files[0]) : $"{files.Length} itens selecionados";
        return t with { Files = files, Selection = summary, Identity = $"explorer:{tab}" };
    }

    private static bool SameWindow(QuickTarget t) => t.Window != 0
        && GetWindowThreadProcessId(t.Window, out uint pid) != 0 && pid == t.Pid;

    private static nint VisibleTab(nint window)
    {
        nint tab = 0;
        while ((tab = FindWindowExW(window, tab, "ShellTabWindowClass", null)) != 0)
            if (IsWindowVisible(tab)) return tab;
        return 0;
    }

    private static nint BrowserWindow(IServiceProvider provider)
    {
        Guid service = new("4c96be40-915c-11cf-99d3-00aa004ae837"); // SID_STopLevelBrowser
        Guid iid = typeof(IShellBrowser).GUID;
        provider.QueryService(ref service, ref iid, out var browser);
        browser.GetWindow(out nint hwnd);
        return hwnd;
    }

    [ComImport, Guid("9ba05972-f6a8-11cf-a442-00a0c90a8f39")] private class ShellWindows { }

    [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        void QueryService(ref Guid service, ref Guid iid, out IShellBrowser browser);
    }

    [ComImport, Guid("000214e2-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(out nint hwnd); // IOleWindow::GetWindow
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint parent, nint after, string cls, string? title);
}

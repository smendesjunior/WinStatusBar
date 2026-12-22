using Microsoft.UI.Xaml;

namespace WinStatusBar.Services;

internal static class WebChatWindow
{
    public static void Prepare(Window window, Windows.Graphics.RectInt32? dimensions = null)
    {
        SetNoActivate(window, true);
        window.AppWindow.MoveAndResize(Offscreen(dimensions ?? new Windows.Graphics.RectInt32(0, 0, 1080, 800)));
    }

    public static void SetNoActivate(Window window, bool on)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        long ex = WinStatusBar.Interop.Win32.GetWindowLongPtr(hwnd, WinStatusBar.Interop.Win32.GWL_EXSTYLE);
        long flags = WinStatusBar.Interop.Win32.WS_EX_NOACTIVATE | WinStatusBar.Interop.Win32.WS_EX_TOOLWINDOW;
        long next = on ? ex | flags : ex & ~flags;
        if (next != ex) WinStatusBar.Interop.Win32.SetWindowLongPtr(hwnd, WinStatusBar.Interop.Win32.GWL_EXSTYLE, next);
    }

    private static Windows.Graphics.RectInt32 Offscreen(Windows.Graphics.RectInt32 b)
    {
        var monitors = WinStatusBar.Interop.Win32.GetMonitors();
        return new(monitors.Select(m => m.Work.Left).DefaultIfEmpty(0).Min() - b.Width - 1024, monitors.Select(m => m.Work.Top).DefaultIfEmpty(0).Min() - b.Height - 1024, b.Width, b.Height);
    }
}

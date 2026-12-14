using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using WinRT.Interop;
using WinStatusBar.Services;
using static WinStatusBar.Interop.Win32;

namespace WinStatusBar.Views;

/// <summary>
/// Só a parte do halo que ultrapassa a AppBar. A faixa acompanha a janela da barra sem reservar mais tela,
/// ativar, receber cliques ou recalcular o desfoque. Os dois visuais usam o mesmo pincel de composição.
/// </summary>
internal sealed class GlowOverflowWindow : Window
{
    private const uint WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20;
    private const uint StripStyles = WS_EX_LAYERED | WS_EX_TRANSPARENT | (uint)(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    private const int GWLP_HWNDPARENT = -8;
    private const uint LWA_COLORKEY = 1, LWA_ALPHA = 2;
    private readonly IntPtr _hwnd;
    private static readonly SUBCLASSPROC Proc = WindowProc;
    private static unsafe IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData)
    {
        if (msg == WM_NCCALCSIZE) return 0;
        if (msg == 0x0014 /* WM_ERASEBKGND */) return 1;
        var result = DefSubclassProc(hWnd, msg, wParam, lParam);
        // O presenter reaplica os estilos ao mostrar a janela. Preserve a passagem dos cliques.
        if (msg == WM_STYLECHANGING)
        {
            var styles = (STYLESTRUCT*)lParam;
            if ((int)wParam == GWL_EXSTYLE) styles->styleNew = (styles->styleNew & ~FrameExStyles) | StripStyles;
            if ((int)wParam == GWL_STYLE) styles->styleNew &= ~FrameStyles;
        }
        return result;
    }
    private (int X, int Y, GlowSlice Slice, Vector2 Size)? _shown;
    public SpriteVisual Halo { get; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);

    public GlowOverflowWindow(IntPtr owner, SpriteVisual source)
    {
        _hwnd = WindowNative.GetWindowHandle(this);
        AppWindow.IsShownInSwitchers = false;
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
        AppWindow.SetPresenter(presenter);
        SetWindowSubclass(_hwnd, Proc, 0x5744, 0);
        EnforceChromeless(_hwnd);
        SetWindowLongPtr(_hwnd, GWLP_HWNDPARENT, owner.ToInt64());
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, GetWindowLongPtr(_hwnd, GWL_EXSTYLE) | StripStyles);
        // O WinUI mantém um fundo branco sob a superfície de composição. A chave de cor
        // retira só esse fundo, preservando o canal alfa do halo acima dele.
        if (!SetLayeredWindowAttributes(_hwnd, 0xffffff, 255, LWA_ALPHA | LWA_COLORKEY))
        {
            int error = Marshal.GetLastWin32Error();
            Close();
            throw new System.ComponentModel.Win32Exception(error);
        }

        var host = new Canvas { IsHitTestVisible = false };
        Content = host;
        SystemBackdrop = new TintBackdrop();
        host.Loaded += (_, _) => TintBackdrop.EnableDesktopTransparency(host.XamlRoot);
        Halo = source.Compositor.CreateSpriteVisual();
        Halo.Brush = source.Brush;
        Halo.Opacity = source.Opacity;
        ElementCompositionPreview.SetElementChildVisual(host, Halo);
    }

    public void ShowStrip(int barX, int barBottom, GlowSlice slice, Vector2 size)
    {
        var next = (barX, barBottom, slice, size);
        if (_shown == next) return;
        _shown = next;
        Halo.Size = size;
        float scale = slice.WidthDip / size.X;
        Halo.Scale = new Vector3(scale, scale, 1);
        Halo.Offset = new Vector3(slice.OffsetX, slice.OffsetY, 0);
        SetWindowPos(_hwnd, HWND_TOPMOST, barX + slice.X, barBottom, slice.Width, slice.Height,
            SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        if (!AppWindow.IsVisible) AppWindow.Show(false);
    }

    public void HideStrip()
    {
        if (_shown is null) return;
        _shown = null;
        AppWindow.Hide();
    }
}

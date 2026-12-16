using System.Runtime.InteropServices;
using Windows.UI.ViewManagement;
using WinStatusBar.Core.Clip;
using static WinStatusBar.Interop.Win32;

namespace WinStatusBar.Clip;

/// <summary>
/// Sombra externa da prateleira e da conversa. Janela auxiliar da própria barra, sem ativação ou entrada.
/// A superfície permanece na posição final enquanto o compositor anima o conteúdo.
/// </summary>
internal sealed class ClipShelfShadow : IDisposable
{
    private const uint WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20;
    private const uint ULW_ALPHA = 2, SW_HIDE = 0;
    private readonly IntPtr _owner;
    private readonly bool _elevated;
    private readonly AccessibilitySettings _accessibility = new();
    private IntPtr _hwnd;
    private (int Width, int Height, int Radius, uint Dpi, bool Dark) _texture;
    private int _x, _y;
    private bool _shown, _disposed;

    public ClipShelfShadow(IntPtr owner, bool elevated = false) => (_owner, _elevated) = (owner, elevated);

    public void Position(int x, int y, int width, int height, int cornerPx, uint dpi, bool show)
    {
        if (_disposed || (!show && _shown)) return;
        if (width <= 0 || height <= 0 || _accessibility.HighContrast) { Hide(); return; }

        if (_hwnd == IntPtr.Zero)
        {
            if (!Native.IsWindow(_owner)) return;
            long topmost = GetWindowLongPtr(_owner, GWL_EXSTYLE) & WS_EX_TOPMOST;
            uint styles = WS_EX_LAYERED | WS_EX_TRANSPARENT | (uint)(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | topmost);
            _hwnd = CreateWindowExW(styles, "STATIC", "", (uint)WS_POPUP, 0, 0, 0, 0,
                _owner, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) return;
            RemoveDwmChrome(_hwnd);
        }

        dpi = Math.Clamp(dpi == 0 ? 96u : dpi, 48u, 960u);
        double scale = dpi / 96d;
        int margin = (int)Math.Ceiling(ClipShelfContour.Spread * scale);
        int radius = Math.Clamp(cornerPx, 0, Math.Min(width, height) / 2);
        int left = x - margin, top = y - margin;
        bool dark = App.IsDarkTheme;
        var texture = (width, height, radius, dpi, dark);
        if (_texture != texture)
        {
            if (!Upload(left, top, width, height, radius, margin, scale, dark)) { Hide(); return; }
            _texture = texture;
            _x = left; _y = top;
        }
        // No pré-layout, o HWND continua oculto e com a textura pronta para a primeira abertura.
        if (!show) return;
        // SWP_NOZORDER preserva a relação com o dono, inclusive se o dono for topmost.
        if (_shown && _x == left && _y == top) return;
        if (!SetWindowPos(_hwnd, IntPtr.Zero, left, top, 0, 0,
            SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW))
        {
            Hide();
            return;
        }
        _x = left; _y = top; _shown = true;
    }

    public void Hide()
    {
        if (!_shown) return;
        _shown = false;
        if (Native.IsWindow(_hwnd)) ShowWindow(_hwnd, (int)SW_HIDE);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Native.IsWindow(_hwnd)) DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
        _shown = false;
    }

    private unsafe bool Upload(int x, int y, int width, int height, int radius, int margin, double scale, bool dark)
    {
        // Limite de 256 MiB para a superfície de uma janela, inclusive em monitores ultralargos.
        if ((width + 2L * margin) * (height + 2L * margin) > 64L * 1024 * 1024) return false;
        var size = new SIZE { cx = width + 2 * margin, cy = height + 2 * margin };
        var info = new BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = size.cx, biHeight = -size.cy,
            biPlanes = 1, biBitCount = 32 // BI_RGB, linhas de cima para baixo
        };
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return false;
        IntPtr bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            bitmap = CreateDIBSection(dc, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) return false;
            ClipShelfContour.Draw(new Span<uint>(bits.ToPointer(), size.cx * size.cy), width, height, radius, margin, scale, dark, _elevated);
            previous = SelectObject(dc, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) return false;
            var target = new Native.POINT { X = x, Y = y };
            var origin = new Native.POINT();
            var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = 1 }; // AC_SRC_ALPHA
            return UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref target, ref size, dc,
                ref origin, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
            DeleteDC(dc);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER info,
        uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr destination,
        ref Native.POINT position, ref SIZE size, IntPtr source, ref Native.POINT origin,
        uint colorKey, ref BlendFunction blend, uint flags);

    public void ApplyRegion(int width, int height, int radius)
    {
        var region = ShelfRegion(width, height, radius);
        if (region != IntPtr.Zero && SetWindowRgn(_owner, region, true) == 0)
            DeleteObject(region); // Em caso de sucesso, o Windows assume a região.
    }

    static IntPtr ShelfRegion(int width, int height, int radius)
    {
        // RGNDATAHEADER seguido de RECTs em ordem vertical. A faixa central é um único RECT.
        // CreateRoundRectRgn arredonda a seu critério e deixa degraus além dos pixels com cobertura parcial.
        const int header = 8, rectangle = 4;
        var data = new int[header + (2 * radius + 1) * rectangle];
        int index = header;
        void Add(int top, int bottom, int inset)
        {
            if (bottom <= top || width <= 2 * inset) return;
            data[index++] = inset;
            data[index++] = top;
            data[index++] = width - inset;
            data[index++] = bottom;
        }
        for (int y = 0; y < radius; y++) Add(y, y + 1, ClipShelfContour.Inset(y, radius));
        Add(radius, height - radius, 0);
        for (int y = radius - 1; y >= 0; y--) Add(height - y - 1, height - y, ClipShelfContour.Inset(y, radius));
        data[0] = header * sizeof(int);
        data[1] = 1; // RDH_RECTANGLES
        data[2] = (index - header) / rectangle;
        data[3] = (index - header) * sizeof(int);
        data[6] = width;
        data[7] = height;
        IntPtr region = ExtCreateRegion(IntPtr.Zero, (uint)(index * sizeof(int)), data);
        return region != IntPtr.Zero ? region :
            CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
    }

    [DllImport("gdi32.dll")] static extern IntPtr ExtCreateRegion(IntPtr transform, uint size, [In] int[] data);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int x, int y, int right, int bottom, int ellipseWidth, int ellipseHeight);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
}

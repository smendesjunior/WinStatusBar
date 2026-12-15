using System.Runtime.InteropServices;
using Windows.UI.ViewManagement;
using static WinStatusBar.Interop.Win32;

namespace WinStatusBar.Clip;

/// <summary>
/// Sombra externa da prateleira. Janela auxiliar da própria barra, sem ativação ou entrada.
/// O Windows conserva a superfície enquanto ela desliza e também quando fica oculta.
/// </summary>
internal sealed class ClipShelfShadow : IDisposable
{
    private const uint WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20;
    private const uint ULW_ALPHA = 2, SW_HIDE = 0;
    private readonly IntPtr _owner;
    private readonly AccessibilitySettings _accessibility = new();
    private IntPtr _hwnd;
    private (int Width, int Height, int Radius, uint Dpi) _texture;
    private int _x, _y;
    private bool _shown, _disposed;

    public ClipShelfShadow(IntPtr owner) => _owner = owner;

    public void Show(int x, int y, int width, int height, int cornerPx, uint dpi)
    {
        if (_disposed) return;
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
        int margin = (int)Math.Ceiling(24 * scale);
        int radius = Math.Clamp(cornerPx, 0, Math.Min(width, height) / 2);
        int left = x - margin, top = y - margin;
        var texture = (width, height, radius, dpi);
        if (_texture != texture)
        {
            if (!Upload(left, top, width, height, radius, margin, scale)) { Hide(); return; }
            _texture = texture;
            _x = left; _y = top;
        }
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

    private unsafe bool Upload(int x, int y, int width, int height, int radius, int margin, double scale)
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
            Draw(new Span<uint>(bits.ToPointer(), size.cx * size.cy), width, height, radius, margin, scale);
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

    // Distância ao retângulo arredondado para duas camadas: ambiente e luz deslocada para baixo.
    // Preto pré-multiplicado tem RGB zero. A parte coberta pela barra também tem alfa zero.
    private static void Draw(Span<uint> pixels, int width, int height, int radius, int pad, double scale)
    {
        int stride = width + 2 * pad, edge = radius + pad;
        double center = height / 2d, straight = center - radius, offset = 4 * scale;
        pixels.Clear();
        int sample = -1;
        for (int row = 0; row < height + 2 * pad; row++)
        {
            var line = pixels.Slice(row * stride, stride);
            double y = row + .5 - pad - center;
            double dy = Math.Max(0, Math.Abs(y) - straight);
            double castY = Math.Max(0, Math.Abs(y - offset) - straight);
            if (dy == 0 && castY == 0)
            {
                // As duas laterais retas repetem a mesma faixa. Nenhum cálculo no centro.
                if (sample >= 0)
                {
                    pixels.Slice(sample, pad).CopyTo(line);
                    pixels.Slice(sample + stride - pad, pad).CopyTo(line[^pad..]);
                    continue;
                }
                sample = row * stride;
            }

            int limit = dy == 0 ? pad : edge;
            for (int col = 0; col < limit; col++)
            {
                double dx = edge - col - .5;
                double distance = Math.Sqrt(dx * dx + dy * dy) - radius;
                if (distance <= 0) break;
                double cast = Math.Sqrt(dx * dx + castY * castY) - radius;
                line[col] = line[stride - 1 - col] = Alpha(distance, cast, scale);
            }
            if (dy > radius)
                line.Slice(edge, width - 2 * radius).Fill(Alpha(dy - radius, castY - radius, scale));
        }
    }

    private static uint Alpha(double distance, double cast, double scale)
    {
        double d = distance / scale, k = Math.Max(0, cast / scale);
        double fade = Math.Clamp((24 - d) / 5, 0, 1);
        double opacity = 45 * Math.Exp(-d * d / 154) + 54 * Math.Exp(-k * k / 80)
                        + 24 * Math.Exp(-d * d / 10);
        return (uint)Math.Round(opacity * fade) << 24;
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
}

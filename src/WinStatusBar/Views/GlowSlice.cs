namespace WinStatusBar.Views;

/// <summary>Recorte do halo que passa do limite inferior da barra. A janela usa pixels inteiros e o desenho mantém as frações em DIPs.</summary>
internal readonly record struct GlowSlice(int X, int Width, int Height, float OffsetX, float OffsetY, float WidthDip)
{
    public static GlowSlice? Below(int barWidth, int barHeight, double x, double y, double width, double height, double dpiScale)
    {
        int left = Math.Max(0, (int)Math.Floor(x * dpiScale));
        int right = Math.Min(barWidth, (int)Math.Ceiling((x + width) * dpiScale));
        int bottom = (int)Math.Ceiling((y + height) * dpiScale);
        if (right <= left || bottom <= barHeight || y * dpiScale >= barHeight) return null;

        return new GlowSlice(left, right - left, bottom - barHeight,
            (float)(x - left / dpiScale), (float)(y - barHeight / dpiScale), (float)width);
    }
}

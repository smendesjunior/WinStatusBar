namespace WinStatusBar.Core.Clip;

/// <summary>Área útil em pixels físicos. O tamanho escolhido acompanha a escala do monitor.</summary>
public readonly record struct ClipBarLayout(int X, int Y, int Width, int Height)
{
    public const double DefaultHeight = 288;
    public const double ChromeHeight = 88;

    public static ClipBarLayout Fit(int left, int top, int right, int bottom, uint dpi, double heightDip = DefaultHeight)
    {
        double scale = dpi > 0 ? dpi / 96d : 1;
        int available = Math.Max(1, bottom - top);
        // Até metade da tela nas resoluções baixas, sem deixar os controles inacessíveis.
        int min = Math.Min(available, (int)Math.Round(216 * scale));
        int max = Math.Clamp(available / 2, min, (int)Math.Round(416 * scale));
        int height = Math.Clamp((int)Math.Round(heightDip * scale), min, max);
        return new(left, bottom - height, Math.Max(1, right - left), height);
    }

    /// <summary>A roda vertical também percorre os cartões na horizontal, inclusive em touchpads.</summary>
    public static double Scroll(double current, double limit, double step, int wheelDelta)
        => Math.Clamp(current - step * wheelDelta / 120d, 0, Math.Max(0, limit));
}

namespace WinStatusBar.Core.QuickActions;

/// <summary>Coordena a abertura e o crescimento do painel em pixels físicos da área útil.</summary>
public static class PromptPlacement
{
    /// <summary>Limita o painel à área útil. Quando necessário, a parte fixa pode superar os dois terços usuais.</summary>
    public static (int Width, int Height) Size(int workWidth, int workHeight, double scale,
        double width, double desired, double fixedHeight, int edgeX, int edgeY)
    {
        int widthLimit = Math.Max(1, workWidth), heightLimit = Math.Max(1, workHeight);
        int w = Math.Clamp((int)Math.Ceiling(width * scale) + edgeX, 1, widthLimit);
        int minimum = Math.Clamp((int)Math.Ceiling(fixedHeight * scale) + edgeY, 1, heightLimit);
        int limit = Math.Max(minimum, heightLimit * 2 / 3);
        int h = Math.Clamp((int)Math.Ceiling(desired * scale) + edgeY, minimum, limit);
        return (w, h);
    }

    public static (int X, int Y) Position(int left, int top, int right, int bottom,
        int width, int height, bool center, (int X, int Y)? dragged = null)
    {
        int lastX = Math.Max(left, right - width), lastY = Math.Max(top, bottom - height);
        int x = dragged?.X ?? left + (lastX - left) / 2;
        int y = dragged?.Y ?? top + (center ? (lastY - top) / 2 : 12);
        return (Math.Clamp(x, left, lastX), Math.Clamp(y, top, lastY));
    }
}

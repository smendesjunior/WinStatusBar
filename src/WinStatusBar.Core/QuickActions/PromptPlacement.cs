namespace WinStatusBar.Core.QuickActions;

/// <summary>Coordena a abertura e o crescimento do painel em pixels físicos da área útil.</summary>
public static class PromptPlacement
{
    public static (int X, int Y) Position(int left, int top, int right, int bottom,
        int width, int height, bool center, (int X, int Y)? dragged = null)
    {
        int lastX = Math.Max(left, right - width), lastY = Math.Max(top, bottom - height);
        int x = dragged?.X ?? left + (lastX - left) / 2;
        int y = dragged?.Y ?? top + (center ? (lastY - top) / 2 : 12);
        return (Math.Clamp(x, left, lastX), Math.Clamp(y, top, lastY));
    }
}

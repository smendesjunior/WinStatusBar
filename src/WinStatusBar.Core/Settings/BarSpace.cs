namespace WinStatusBar.Core.Settings;

public static class BarSpace
{
    // Margem externa do menu, borda, preenchimento e espaço para a rolagem ficam fora do conteúdo.
    public static (double Width, double Height) FlyoutSpace(double workWidth, double workHeight, double scale)
        => (Math.Max(1, workWidth / scale - 16), Math.Max(1, workHeight / scale - 16));

    public static (double Column, bool Pivot) QuotaColumns(double available, bool api, double natural, double spacing, double inset)
    {
        bool pivot = api && available < natural * 2 + spacing;
        return (Math.Clamp(available - (pivot ? 2 * inset + 2 : 0), 1, natural), pivot);
    }

    public static (double Size, double Height) TextScale(double size, double height, double ratio)
    {
        double scaled = Math.Max(Math.Min(size, 9), size * ratio);
        return (scaled, height > 0 ? Math.Max(scaled + 2, height * ratio) : height);
    }

    public static string LayoutKey(double width, double box, string? language, double scale, double? dpi,
        IEnumerable<string> shortcuts, IEnumerable<string> modules, IEnumerable<string> quotas, bool codex, bool claude) =>
        string.Join("|", Math.Round(width), Math.Round(box), language, scale, dpi,
            string.Join(",", shortcuts), string.Join(",", modules), string.Join(",", quotas), codex, claude);

    /// <summary>
    /// Splits the bar around the search box. The box stays at the geometric center while both groups fit in their half;
    /// otherwise it moves toward the side with spare room, so every module and shortcut stays visible.
    /// </summary>
    public static (double Left, double Right) Allocate(double width, double trigger, double leftMinimum, double rightMinimum)
    {
        double available = Math.Max(0, width - trigger);
        double half = available / 2;
        leftMinimum = Math.Max(0, leftMinimum);
        rightMinimum = Math.Max(0, rightMinimum);
        if (leftMinimum <= half && rightMinimum <= half) return (half, half);
        if (leftMinimum + rightMinimum >= available)
        {
            // Not even the compacted bar fits: share the shortage in proportion to each side.
            double total = leftMinimum + rightMinimum;
            double left = total <= 0 ? half : available * leftMinimum / total;
            return (left, available - left);
        }
        // Only the larger side grows; the other keeps all its spare room minus what was lent.
        if (rightMinimum > half) return (available - rightMinimum, rightMinimum);
        return (leftMinimum, available - leftMinimum);
    }
}

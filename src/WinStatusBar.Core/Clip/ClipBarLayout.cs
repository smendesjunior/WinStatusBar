namespace WinStatusBar.Core.Clip;

/// <summary>Área útil em pixels físicos. O tamanho escolhido acompanha a escala do monitor.</summary>
public readonly record struct ClipBarLayout(int X, int Y, int Width, int Height)
{
    public const double DefaultHeight = 288;
    public const double ChromeHeight = 88;
    public const double CornerRadius = 26;
    public const double Inset = 28;

    public static ClipBarLayout Fit(int left, int top, int right, int bottom, uint dpi, double heightDip = DefaultHeight)
    {
        double scale = dpi > 0 ? dpi / 96d : 1;
        int available = Math.Max(1, bottom - top);
        // Até metade da tela nas resoluções baixas, sem deixar os controles inacessíveis.
        int min = Math.Min(available, (int)Math.Round(216 * scale));
        int max = Math.Clamp(available / 2, min, (int)Math.Round(416 * scale));
        int height = Math.Clamp((int)Math.Round(heightDip * scale), min, max);
        int width = Math.Max(1, right - left);
        int gap = (int)Math.Round(Inset * scale);
        // Reduzir a margem antes de sacrificar os botões em monitores estreitos ou de escala alta.
        int side = Math.Clamp((width - (int)Math.Round(380 * scale)) / 2, 0, gap);
        int below = Math.Min(gap, (available - height) / 2);
        return new(left + side, bottom - height - below, width - 2 * side, height);
    }

    public int Radius(uint dpi) => Math.Min(Math.Min(Width, Height) / 2,
        (int)Math.Round(CornerRadius * (dpi == 0 ? 1 : dpi / 96d)));

    /// <summary>A roda vertical também percorre os cartões na horizontal, inclusive em touchpads.</summary>
    public static double Scroll(double current, double limit, double step, int wheelDelta)
        => Math.Clamp(current - step * wheelDelta / 120d, 0, Math.Max(0, limit));
}

/// <summary>Posição pelo tempo do quadro, sem somar passos nem presumir uma frequência de tela.</summary>
public readonly record struct ClipShelfMotion(int From, int To, double DurationMs)
{
    public static ClipShelfMotion Start(int offset, int travel, bool opening)
    {
        int to = opening ? 0 : travel;
        // Ao inverter o sentido, encurtar o tempo conforme a distância restante.
        double fraction = travel > 0 ? Math.Abs(to - offset) / (double)travel : 0;
        return new(offset, to, (opening ? 170 : 110) * Math.Sqrt(fraction));
    }

    public int OffsetAfter(double elapsedMs)
    {
        if (elapsedMs >= DurationMs) return To;
        if (elapsedMs <= 0) return From;
        double t = elapsedMs / DurationMs;
        // Na entrada chegar em repouso. Na saída sair do repouso com a curva inversa.
        double u = From > To ? 1 - t : t;
        double k = u * u * (1.75 - .75 * u);
        return (int)Math.Round(From > To ? To + (From - To) * k : From + (To - From) * k);
    }
}

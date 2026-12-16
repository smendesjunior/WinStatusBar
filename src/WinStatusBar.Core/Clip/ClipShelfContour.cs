namespace WinStatusBar.Core.Clip;

/// <summary>Contorno da barra em pixels físicos, compartilhado pela região de entrada e pelo plano com alfa.</summary>
public static class ClipShelfContour
{
    public const int Spread = 44;

    // O HWND contém apenas os pixels com distância ao arco <= -0,5. O primeiro centro de pixel
    // nessa condição está a ceil(r - 0,5 - sqrt((r - 0,5)^2 - (r - 0,5 - y)^2)) da lateral.
    public static int Inset(int row, int radius) => row >= radius ? 0 :
        (int)Math.Ceiling(radius - .5 - Math.Sqrt(row * (2d * radius - 1 - row)));

    // A faixa de um pixel que atravessa a curva é composta sobre a sombra, e a parte interna
    // do mesmo filete é composta sobre o acrílico. UpdateLayeredWindow exige BGRA pré-multiplicado.
    static uint Pixel(double distance, double cast, double scale, bool dark, bool elevated)
    {
        double rim = Math.Max(0, 1 - Math.Abs(distance + .5));
        // No chat o acrílico já chega à borda. Evite uma linha opaca nas partes retas e
        // mantenha a cobertura parcial na parte externa dos arcos para suavizar o recorte.
        if (elevated) rim *= distance <= -.5 ? .14 : .72;
        double alpha = 255 * rim;
        if (distance > -.5)
        {
            double d = Math.Max(0, distance / scale), k = Math.Max(0, cast / scale);
            // O painel da conversa fica mais elevado. A penumbra permanece do lado externo.
            double shadow = elevated
                ? 18 * Math.Exp(-d * d / 520) + 29 * Math.Exp(-k * k / 240)
                : 16 * Math.Exp(-d * d / 520) + 22 * Math.Exp(-k * k / 180);
            if (elevated && d > Spread - 5) shadow *= Math.Max(0, (Spread - d) / 5);
            alpha += (1 - rim) * shadow;
        }
        uint a = (uint)Math.Round(alpha) << 24;
        if (rim == 0) return a;
        uint red = (uint)Math.Round(rim * (dark ? 69 : 250));
        uint green = (uint)Math.Round(rim * (dark ? 70 : 251));
        uint blue = (uint)Math.Round(rim * (dark ? 77 : 253));
        return a | red << 16 | green << 8 | blue;
    }

    public static void Draw(Span<uint> pixels, int width, int height, int radius, int pad, double scale, bool dark, bool elevated = false)
    {
        int stride = width + 2 * pad, edge = radius + pad;
        double center = height / 2d, straight = center - radius, offset = (elevated ? 9 : 7) * scale;
        pixels.Clear();
        int sample = -1;
        for (int row = 0; row < height + 2 * pad; row++)
        {
            var line = pixels.Slice(row * stride, stride);
            double y = row + .5 - pad - center;
            double dy = Math.Max(0, Math.Abs(y) - straight);
            double castY = Math.Max(0, Math.Abs(y - offset) - straight);
            if (dy == 0 && castY == 0 && radius > 0)
            {
                // Reutilizar a faixa central das duas laterais, inclusive a borda de 1 px.
                if (sample >= 0)
                {
                    int strip = pad + 1;
                    pixels.Slice(sample, strip).CopyTo(line);
                    pixels.Slice(sample + stride - strip, strip).CopyTo(line[^strip..]);
                    continue;
                }
                sample = row * stride;
            }

            for (int col = 0; col < edge; col++)
            {
                double dx = edge - col - .5;
                double distance = Math.Sqrt(dx * dx + dy * dy) - radius;
                if (distance <= -1.5) break;
                double cast = Math.Sqrt(dx * dx + castY * castY) - radius;
                line[col] = line[stride - 1 - col] = Pixel(distance, cast, scale, dark, elevated);
            }
            if (Math.Abs(y) > center - 1.5)
                line.Slice(edge, width - 2 * radius).Fill(Pixel(Math.Abs(y) - center, Math.Abs(y - offset) - center, scale, dark, elevated));
        }
    }
}

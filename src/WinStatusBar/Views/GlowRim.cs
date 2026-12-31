namespace WinStatusBar.Views;

/// <summary>Máscara externa em BGRA pré-multiplicado, calculada apenas ao mudar tamanho ou DPI.</summary>
internal static class GlowRim
{
    // A pílula de 36 DIPs tem 6 DIPs livres acima e abaixo na barra de 48.
    public const float Pad = 6;

    // No Mica escuro (nível 34), 10% de cor sobre o fundo chega a 56 no canal
    // mais forte. No preto a mesma mistura chega a apenas 26. Resolve a mistura
    // para manter o pico próximo ao do Mica, sem aumentar a extensão do halo.
    public static float Opacity(Windows.UI.Color? background, float breath)
    {
        const float reference = 34f;
        float level = background is { } c ? (c.R + 2 * c.G + c.B) / 4f : reference;
        float baseOpacity = 0.10f + 0.03f * (breath - 1f);
        if (level >= reference) return baseOpacity;
        float peak = reference + (255f - reference) * baseOpacity;
        // As cores intermediárias do arco-íris não chegam a 255. Compensa parte
        // dessa diferença nos fundos mais escuros e limita a intensidade.
        float target = peak + Math.Min(8f, (reference - level) * 0.5f);
        return Math.Min(0.255f, (target - level) / (255f - level));
    }

    public static byte[] Create(int width, int height, float pillWidth, float pillHeight, float radius)
    {
        var pixels = new byte[checked(width * height * 4)];
        double stepX = (pillWidth + 2 * Pad) / width, stepY = (pillHeight + 2 * Pad) / height;
        for (int y = 0; y < height; y++)
        {
            double dy = Math.Max(0, Math.Abs(y + 0.5 - height * 0.5) * stepY - (pillHeight * 0.5 - radius));
            for (int x = 0; x < width; x++)
            {
                double dx = Math.Max(0, Math.Abs(x + 0.5 - width * 0.5) * stepX - (pillWidth * 0.5 - radius));
                // Distância do centro de cada pixel ao retângulo arredondado da pílula.
                double d = Math.Sqrt(dx * dx + dy * dy) - radius;
                if (d < 0 || d >= Pad) continue;
                // Queda suave, com derivada nula na borda e no fim do halo.
                double u = d / Pad;
                double fade = 1 - u * u * (3 - 2 * u);
                // A queda quadrática apagava os tons médios antes de metade da margem.
                byte alpha = (byte)Math.Round(255 * Math.Pow(fade, 1.4));
                int i = (y * width + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = alpha;
            }
        }
        return pixels;
    }
}

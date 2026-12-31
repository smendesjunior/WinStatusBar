using WinStatusBar.Views;
using Xunit;

namespace WinStatusBar.Tests;

public class GlowRimTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(11, 21, 28)]
    [InlineData(12, 13, 13)]
    public void DarkTitlesKeepAVisibleButBoundedHalo(byte r, byte g, byte b)
    {
        var color = Windows.UI.Color.FromArgb(255, r, g, b);
        float level = (r + 2 * g + b) / 4f;
        foreach (float breath in new[] { 0.70f, 1f, 1.12f })
        {
            float opacity = GlowRim.Opacity(color, breath);
            Assert.InRange(opacity, 0.16f, 0.255f);
            // Intensidade composta sobre o fundo, incluindo a fase mais fraca.
            Assert.InRange(level + (255 - level) * opacity, 59f, 66f);
        }
    }

    [Fact]
    public void BlackTitleHasASoftShoulderWithoutReachingTheTabs()
    {
        var pixels = GlowRim.Create(210, 72, 128, 36, 18);
        float opacity = GlowRim.Opacity(Windows.UI.Color.FromArgb(255, 0, 0, 0), 0.70f);
        float Light(int y) => pixels[(y * 210 + 105) * 4 + 3] * opacity;
        Assert.InRange(Light(63), 59f, 64f);
        Assert.InRange(Light(65), 42f, 50f);
        Assert.InRange(Light(67), 20f, 26f);
        Assert.InRange(Light(70), 0f, 2f);
        Assert.Equal(0f, Light(71));
    }

    [Fact]
    public void OtherTitlesAndTransparentBarsUseTheNormalIntensity()
    {
        foreach (var color in new Windows.UI.Color?[] { null, Windows.UI.Color.FromArgb(255, 27, 36, 42), Windows.UI.Color.FromArgb(255, 245, 245, 245) })
            Assert.Equal(0.10f, GlowRim.Opacity(color, 1f));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    public void OuterRimFadesFromTheFirstPixelOnAllSides(double dpi)
    {
        // Arredonda a superfície inteira como DrawMasks. A 125% e 175% cada margem tem meio pixel adicional.
        int pad = (int)Math.Ceiling(GlowRim.Pad * dpi);
        int width = (int)Math.Ceiling((128 + 2 * GlowRim.Pad) * dpi);
        int height = (int)Math.Ceiling((36 + 2 * GlowRim.Pad) * dpi);
        byte[] pixels = GlowRim.Create(width, height, 128, 36, 18);
        int Alpha(int x, int y) => pixels[(y * width + x) * 4 + 3];
        int previous = 256; // O primeiro pixel pode coincidir com a borda (alfa 255).
        for (int i = 0; i < pad; i++)
        {
            int b = Alpha(width / 2, height - pad + i);
            Assert.Equal(b, Alpha(width / 2, pad - 1 - i));
            // A linha central pode cair entre dois pixels na ponta semicircular.
            int left = Alpha(pad - 1 - i, height / 2);
            Assert.Equal(left, Alpha(width - pad + i, height / 2));
            Assert.InRange(Math.Abs(b - left), 0, 2);
            Assert.True(b <= previous);
            if (i < pad - 1) Assert.True(b < previous);
            if (i == 0) Assert.InRange(b, 230, 255);
            if (i < 2 * dpi) Assert.InRange(b, 110, 255);
            if (i >= 3 * dpi) Assert.InRange(b, 0, 97);
            previous = b;
        }
        Assert.InRange(previous, 0, 2);
        Assert.True(height <= 48 * dpi);
        Assert.Equal(0, Alpha(width / 2, height - pad - 1));
        Assert.Equal(0, Alpha(width / 2, height / 2));
    }
}

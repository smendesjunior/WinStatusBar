using WinStatusBar.Core.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public class ClipBarLayoutTests
{
    [Theory]
    [InlineData(0, 48, 1920, 1032, 96, 288, 28, 28, 26)]
    [InlineData(-2560, -120, 0, 1240, 144, 432, 42, 42, 39)]
    [InlineData(1952, 48, 3200, 720, 120, 336, 35, 35, 32)]
    [InlineData(-800, 0, 0, 600, 192, 432, 20, 56, 52)]
    [InlineData(0, 60, 600, 220, 96, 160, 28, 0, 26)]
    [InlineData(0, 0, 1280, 720, 0, 288, 28, 28, 26)]
    public void FloatsInsideWorkingArea(int left, int top, int right, int bottom, uint dpi, int height, int side, int below, int radius)
    {
        var bar = ClipBarLayout.Fit(left, top, right, bottom, dpi);
        Assert.Equal(new ClipBarLayout(left + side, bottom - below - height, right - left - 2 * side, height), bar);
        Assert.Equal(radius, bar.Radius(dpi));
        Assert.True(bar.Y >= top);
    }

    [Theory]
    [InlineData(25, 216)]
    [InlineData(320, 320)]
    [InlineData(600, 416)]
    public void ResizeKeepsBottomEdgeFixed(double request, int expected)
    {
        var bar = ClipBarLayout.Fit(10, 30, 1880, 1000, 96, request);
        Assert.Equal(expected, bar.Height);
        Assert.Equal(972, bar.Y + bar.Height);
    }

    [Theory]
    [InlineData(0, 2560, 144, 2476, 432, 3714, 648)]
    [InlineData(2560, 4480, 96, 1864, 288, 1243, 192)]
    public void MixedDpiMoveKeepsOnlyTheSizeAlreadyFittedToTheDestination(
        int left, int right, uint dpi, int width, int height, int scaledWidth, int scaledHeight)
    {
        var bar = ClipBarLayout.Fit(left, 0, right, 1080, dpi);
        Assert.True(bar.KeepPendingSize(dpi, dpi, width, height));
        Assert.False(bar.KeepPendingSize(dpi, dpi, scaledWidth, scaledHeight));
        Assert.False(bar.KeepPendingSize(dpi, 120, width, height));
        Assert.False(default(ClipBarLayout).KeepPendingSize(dpi, dpi, 0, 0));
    }

    [Theory]
    [InlineData(0, 120, 0)]
    [InlineData(0, -120, 212)]
    [InlineData(106, 30, 53)]
    [InlineData(900, -240, 1000)]
    public void WheelRespectsBoundsAndPartialSteps(double offset, int delta, double expected)
        => Assert.Equal(expected, ClipBarLayout.Scroll(offset, 1000, 212, delta));

    [Theory]
    [InlineData(true, 130)]
    [InlineData(false, 85)]
    public void ShelfTransitionHasOneCompletion(bool opening, int duration)
    {
        var motion = new ClipShelfMotion();
        Assert.False(motion.Active);
        Assert.False(motion.Complete(0));
        int current = motion.Start(opening);
        Assert.True(motion.Active);
        Assert.Equal(duration, motion.DurationMs);
        Assert.Equal(9f, ClipShelfMotion.Travel);
        Assert.True(motion.Complete(current));
        Assert.False(motion.Active);
        Assert.False(motion.Complete(current));
    }

    [Fact]
    public void StaleExitCannotHideReopenedShelf()
    {
        var motion = new ClipShelfMotion();
        int opening = motion.Start(true);
        int closing = motion.Start(false);
        Assert.Equal(opening + 1, closing);
        Assert.False(motion.Complete(opening));
        Assert.True(motion.Active);
        int reopening = motion.Start(true);
        Assert.Equal(closing + 1, reopening);
        Assert.False(motion.Complete(closing));
        Assert.False(motion.Complete(opening));
        Assert.True(motion.Active);
        Assert.Equal(130, motion.DurationMs);
        Assert.True(motion.Complete(reopening));
        Assert.False(motion.Complete(closing));
        Assert.False(motion.Active);
    }

    [Theory]
    [InlineData(96, false)]
    [InlineData(120, true)]
    [InlineData(144, false)]
    [InlineData(192, true)]
    public void ElevatedChatKeepsASoftRimAndStrongerOuterShadow(int dpi, bool dark)
    {
        double scale = dpi / 96d;
        int pad = (int)Math.Ceiling(ClipShelfContour.Spread * scale);
        int radius = (int)Math.Round(20 * scale);
        int w = 8 * radius, h = 4 * radius, stride = w + 2 * pad;
        var original = new uint[stride * (h + 2 * pad)];
        var raised = new uint[original.Length];
        ClipShelfContour.Draw(original, w, h, radius, pad, scale, dark);
        ClipShelfContour.Draw(raised, w, h, radius, pad, scale, dark, elevated: true);
        int middle = pad + w / 2, edge = (pad + h - 1) * stride + middle;
        Assert.Equal(255u, original[edge] >> 24);
        Assert.InRange(raised[edge] >> 24, 30u, 40u);
        Assert.Equal(raised[edge], raised[pad * stride + middle]);
        Assert.Equal(raised[edge], raised[(pad + h / 2) * stride + pad]);
        Assert.Equal(0u, raised[edge - stride]);
        Assert.Equal(0u, raised[raised.Length - stride + middle]);
        int cast = edge + (int)Math.Round(10 * scale) * stride;
        Assert.True(raised[cast] > original[cast]);
        Assert.InRange(raised[cast] >> 24, 39u, 57u);
    }

    [Theory]
    [InlineData(96, false)]
    [InlineData(120, true)]
    [InlineData(144, false)]
    [InlineData(192, true)]
    public void NativeCutAndPremultipliedFringeShareTheSameArc(int dpi, bool dark)
    {
        double scale = dpi / 96d;
        int r = (int)Math.Round(ClipBarLayout.CornerRadius * scale);
        int side = 4 * r, pad = (int)Math.Ceiling(ClipShelfContour.Spread * scale), stride = side + 2 * pad;
        var pixels = new uint[stride * stride];
        ClipShelfContour.Draw(pixels, side, side, r, pad, scale, dark);
        uint Pixel(int x, int y) => pixels[(pad + y) * stride + pad + x];
        int blended = 0;
        for (int y = 0; y < r; y++)
        {
            int inset = ClipShelfContour.Inset(y, r);
            for (int x = 0; x < r; x++)
            {
                double dx = r - x - .5, dy = r - y - .5, distance = Math.Sqrt(dx * dx + dy * dy) - r;
                Assert.Equal(distance <= -.5, x >= inset);
                uint pixel = Pixel(x, y), alpha = pixel >> 24;
                Assert.Equal(pixel, Pixel(side - 1 - x, y));
                Assert.True((pixel & 255) <= alpha && ((pixel >> 8) & 255) <= alpha && ((pixel >> 16) & 255) <= alpha);
                if (distance >= .5) Assert.InRange(alpha, 0u, 38u);
                else if (distance <= -1.5) Assert.Equal(0u, pixel);
                else if (x < inset)
                {
                    // Cobertura fracionária do filete sobre uma sombra de até 38/255.
                    double fraction = .5 - distance;
                    Assert.InRange((double)alpha, 255 * fraction - .5, 255 * fraction + 38 * (1 - fraction) + .5);
                    blended++;
                }
            }
        }
        Assert.True(blended >= r);
        int mid = side / 2;
        Assert.Equal(0u, Pixel(mid, mid));
        Assert.Equal(0u, Pixel(mid, 1));
        Assert.Equal(255u, Pixel(mid, 0) >> 24);
        Assert.Equal(Pixel(mid, 0), Pixel(0, mid));
        Assert.Equal(0u, Pixel(-pad, mid));
        Assert.InRange(Pixel(-(int)(28 * scale), mid) >> 24, 1u, 10u);
        Assert.True(Pixel(mid, side + 8) > Pixel(mid, -9));
    }
}

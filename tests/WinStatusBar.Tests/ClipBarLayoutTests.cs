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
    [InlineData(0, 120, 0)]
    [InlineData(0, -120, 212)]
    [InlineData(106, 30, 53)]
    [InlineData(900, -240, 1000)]
    public void WheelRespectsBoundsAndPartialSteps(double offset, int delta, double expected)
        => Assert.Equal(expected, ClipBarLayout.Scroll(offset, 1000, 212, delta));

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(240)]
    [InlineData(360)]
    public void ShelfUsesElapsedTimeAtAnyRefreshRate(int hertz)
    {
        var enter = ClipShelfMotion.Start(36, 36, true);
        var leave = ClipShelfMotion.Start(0, 36, false);
        int yIn = 36, yOut = 0;
        for (int frame = 0; frame <= hertz / 4; frame++)
        {
            if (frame is 2 or 3) continue; // Dois quadros perdidos.
            double ms = frame * 1000d / hertz;
            int nextIn = enter.OffsetAfter(ms), nextOut = leave.OffsetAfter(ms);
            Assert.InRange(nextIn, 0, yIn);
            Assert.InRange(nextOut, yOut, 36);
            yIn = nextIn;
            yOut = nextOut;
        }
        Assert.Equal(0, yIn);
        Assert.Equal(36, yOut);
        Assert.Equal(0, enter.OffsetAfter(170));
        Assert.Equal(36, leave.OffsetAfter(110));
    }

    [Fact]
    public void ReversingShelfUsesCurrentOffsetAndOnlyTravelsTheRemainingDistance()
    {
        var enter = ClipShelfMotion.Start(24, 24, true);
        int offset = enter.OffsetAfter(70);
        var exit = ClipShelfMotion.Start(offset, 24, false);
        Assert.Equal(offset, exit.OffsetAfter(0));
        var reopen = ClipShelfMotion.Start(exit.OffsetAfter(40), 24, true);
        Assert.Equal(exit.OffsetAfter(40), reopen.OffsetAfter(0));
        Assert.True(reopen.DurationMs > 0 && reopen.DurationMs < enter.DurationMs);
        Assert.Equal(0, reopen.OffsetAfter(400));
        Assert.Equal(0d, ClipShelfMotion.Start(0, 0, false).DurationMs);
        Assert.Equal(0d, ClipShelfMotion.Start(0, 24, true).DurationMs);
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

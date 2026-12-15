using WinStatusBar.Core.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public class ClipBarLayoutTests
{
    [Theory]
    [InlineData(0, 48, 1920, 1032, 96, 288, 24, 24, 26)]
    [InlineData(-2560, -120, 0, 1240, 144, 432, 36, 36, 39)]
    [InlineData(1952, 48, 3200, 720, 120, 336, 30, 30, 32)]
    [InlineData(-800, 0, 0, 600, 192, 432, 20, 48, 52)]
    [InlineData(0, 60, 600, 220, 96, 160, 24, 0, 26)]
    [InlineData(0, 0, 1280, 720, 0, 288, 24, 24, 26)]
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
        Assert.Equal(976, bar.Y + bar.Height);
    }

    [Theory]
    [InlineData(0, 120, 0)]
    [InlineData(0, -120, 212)]
    [InlineData(106, 30, 53)]
    [InlineData(900, -240, 1000)]
    public void WheelRespectsBoundsAndPartialSteps(double offset, int delta, double expected)
        => Assert.Equal(expected, ClipBarLayout.Scroll(offset, 1000, 212, delta));
}

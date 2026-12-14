using WinStatusBar.Views;
using Xunit;

namespace WinStatusBar.Tests;

public class GlowSliceTests
{
    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(1.25, 0.9)]
    [InlineData(1.5, 1.0)]
    [InlineData(1.5, 1.2)]
    [InlineData(2.0, 1.1)]
    public void HaloContinuesAtFirstPixelOfTitleBar(double dpi, double scale)
    {
        int height = (int)Math.Round(48 * scale * dpi);
        double x = 14.25 * scale, y = -6 * scale, width = 154 * scale;
        var slice = GlowSlice.Below(2048, height, x, y, width, 60 * scale, dpi)!.Value;
        Assert.Equal(x * dpi, slice.X + slice.OffsetX * dpi, tolerance: 0.00001);
        Assert.Equal(y * dpi, height + slice.OffsetY * dpi, tolerance: 0.00001);
        Assert.Equal((int)Math.Ceiling((y + 60 * scale) * dpi) - height, slice.Height);
        Assert.Equal((int)Math.Ceiling((x + width) * dpi), slice.X + slice.Width);
    }

    [Fact]
    public void EdgesDoNotPaintOnNeighbouringMonitors()
    {
        var left = GlowSlice.Below(1600, 72, -4, -6, 154, 60, 1.5)!.Value;
        Assert.Equal(0, left.X);
        Assert.Equal(-4, left.OffsetX);
        var right = GlowSlice.Below(1600, 72, 1020, -6, 154, 60, 1.5)!.Value;
        Assert.Equal(1600, right.X + right.Width);
        Assert.Null(GlowSlice.Below(1600, 72, 1100, -6, 154, 60, 1.5));
        Assert.Null(GlowSlice.Below(1600, 72, 0, -6, 154, 54, 1.5));
    }
}

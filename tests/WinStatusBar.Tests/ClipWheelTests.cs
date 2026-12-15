using WinStatusBar.Core.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public class ClipWheelTests
{
    [Fact]
    public void ConsecutiveStepsAccumulateWhileTheViewStillReportsAnOldOffset()
    {
        var wheel = new ClipWheel();
        Assert.Equal(212, wheel.Advance(0, 1000, 212, -120, 0));
        Assert.Equal(424, wheel.Advance(0, 1000, 212, -120, 25));
        Assert.Equal(530, wheel.Advance(80, 1000, 212, -60, 50));
        Assert.Equal(1000, wheel.Advance(450, 1000, 212, -360, 75));
    }

    [Fact]
    public void ReversalStartsAtVisiblePositionAndKeepsAccumulatingInTheNewDirection()
    {
        var wheel = new ClipWheel();
        wheel.Advance(500, 1000, 200, -240, 0);
        Assert.Equal(350, wheel.Advance(550, 1000, 200, 120, 20));
        Assert.Equal(150, wheel.Advance(480, 1000, 200, 120, 40));
        Assert.Equal(0, wheel.Advance(310, 1000, 200, 120, 60));
    }

    [Fact]
    public void NewGestureOrFilterChangeCannotReuseAnOldDestination()
    {
        var wheel = new ClipWheel();
        wheel.Advance(500, 1000, 200, -240, 0);
        Assert.Equal(300, wheel.Advance(100, 1000, 200, -120, 500));
        wheel.Reset();
        Assert.Equal(200, wheel.Advance(0, 1000, 200, -120, 550));
    }
}

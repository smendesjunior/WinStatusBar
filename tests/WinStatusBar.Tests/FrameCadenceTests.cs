using WinStatusBar.Views;
using Xunit;

namespace WinStatusBar.Tests;

public class FrameCadenceTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(24)]
    [InlineData(48)]
    [InlineData(50)]
    public void UnknownAndLowerModesKeepTheLightTimer(int hz)
        => Assert.False(new FrameCadence(hz).UseVerticalBlank);

    [Theory]
    [InlineData(59)]
    [InlineData(60)]
    public void StandardDisplaysDrawOnEveryOtherRefresh(int hz)
    {
        var clock = new FrameCadence(hz);
        Assert.True(clock.UseVerticalBlank);
        Assert.Equal(30, clock.TargetFps);
        for (int i = 0; i < 60; ++i) Assert.Equal(i % 2 == 0, clock.TakePulse());
    }

    [Theory]
    [InlineData(61)]
    [InlineData(75)]
    [InlineData(90)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(165)]
    [InlineData(240)]
    public void FastDisplaysFollowTheirOwnPulsesEvenAtVariableIntervals(int hz)
    {
        var clock = new FrameCadence(hz);
        Assert.True(clock.UseVerticalBlank);
        Assert.Equal(hz, clock.TargetFps);
        for (int i = 0; i < hz; ++i) Assert.True(clock.TakePulse());
    }

    [Fact]
    public void MixedOutputsAreIndependentAndAWindowCanMoveBetweenThem()
    {
        var standard = new FrameCadence(60);
        var fast = new FrameCadence(165);
        int left = 0, right = 0, moving = 0;
        // 660 é o mínimo múltiplo comum. Aos 2 s a janela passa da tela de 60 para a de 165.
        for (int tick = 0; tick < 4 * 660; ++tick)
        {
            if (tick % 11 == 0 && standard.TakePulse())
            {
                ++left;
                if (tick < 2 * 660) ++moving;
            }
            if (tick % 4 == 0 && fast.TakePulse())
            {
                ++right;
                if (tick >= 2 * 660) ++moving;
            }
        }
        Assert.Equal((120, 660, 390), (left, right, moving));
    }

    [Fact]
    public void RenderingFallbackCapsEachOutputAndDoesNotReplayAfterStalls()
    {
        var slower = new FrameCadence(75);
        var faster = new FrameCadence(165);
        int left = 0, right = 0;
        for (int i = 0; i < 1650; ++i)
        {
            if (slower.TakeRendering(i / 165d)) ++left;
            if (faster.TakeRendering(i / 165d)) ++right;
        }
        Assert.Equal((750, 1650), (left, right));
        Assert.True(slower.TakeRendering(30));
        Assert.False(slower.TakeRendering(30));
        Assert.False(slower.TakeRendering(30.001));
        var standard = new FrameCadence(60);
        Assert.True(standard.TakeRendering(0));
        Assert.True(standard.TakeRendering(.065));
        Assert.False(standard.TakeRendering(.066));
    }
}

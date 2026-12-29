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

    private const long GiB = 1L << 30;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASecondGroupJoiningMidCycleKeepsThirtyWakeupsAtSixtyHz(bool chartsFirst)
    {
        var pulses = new MonitorPulses(new FrameCadence(60), FrameCadence.ForCharts(60, 4, 16 * GiB));
        Assert.True(pulses.ShouldEnqueue(!chartsFirst, chartsFirst));
        Assert.Equal((!chartsFirst, chartsFirst), pulses.Take());
        for (int i = 1; i <= 60; ++i)
        {
            Assert.Equal(i % 2 == 0, pulses.ShouldEnqueue(true, true));
            if (i % 2 == 0) Assert.Equal((true, true), pulses.Take());
        }
    }

    [Fact]
    public void ChartPulseJoinsPendingEffectsWithoutEnqueuingASecondFrame()
    {
        var pulses = new MonitorPulses(new FrameCadence(120), FrameCadence.ForCharts(120, 4, 16 * GiB));
        Assert.True(pulses.ShouldEnqueue(true, true));
        Assert.Equal((true, true), pulses.Take());
        Assert.True(pulses.ShouldEnqueue(true, true)); // Só os efeitos neste pulso.
        for (int i = 0; i < 3; ++i) Assert.False(pulses.ShouldEnqueue(true, true));
        Assert.Equal((true, true), pulses.Take());
        Assert.Equal((false, false), pulses.Take());
        Assert.True(pulses.ShouldEnqueue(true, true));
        Assert.Equal((true, false), pulses.Take());
    }

    [Theory]
    [InlineData(59)]
    [InlineData(60)]
    [InlineData(75)]
    [InlineData(165)]
    public void ChartsCanUseEveryRefreshWithoutChangingOtherEffects(int hz)
    {
        var charts = FrameCadence.ForCharts(hz, 20, 64 * GiB);
        var effects = new FrameCadence(hz);
        Assert.Equal(hz, charts.TargetFps);
        for (int i = 0; i < 2 * hz; ++i)
        {
            Assert.True(charts.TakePulse());
            Assert.Equal(hz > 60 || i % 2 == 0, effects.TakePulse());
        }
    }

    [Theory]
    [InlineData(4, 16, 30)]
    [InlineData(8, 8, 30)]
    [InlineData(8, 4, 30)]
    [InlineData(5, 9, 165)]
    [InlineData(8, 0, 165)]
    public void ChartBudgetUsesLogicalProcessorsAndKnownMemory(int cores, int gib, int expected)
        => Assert.Equal(expected, FrameCadence.ForCharts(165, cores, gib * GiB).TargetFps);

    [Theory]
    [InlineData(60)]
    [InlineData(75)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(165)]
    [InlineData(240)]
    public void ModestPcsSpreadThirtyFramesAcrossEachSecondOfPulses(int hz)
    {
        var charts = FrameCadence.ForCharts(hz, 4, 16 * GiB);
        int count = 0, previous = -1;
        for (int i = 0; i < 10 * hz; ++i)
        {
            if (!charts.TakePulse()) continue;
            if (previous >= 0) Assert.InRange(i - previous, hz / 30, (hz + 29) / 30);
            previous = i;
            ++count;
        }
        Assert.Equal(300, count);
    }

    [Theory]
    [InlineData(0, 20, 30)]
    [InlineData(1, 20, 30)]
    [InlineData(60, 20, 60)]
    [InlineData(165, 4, 30)]
    public void ChartFallbackHandlesUnknownDisplaysAndDropsStaleFrames(int hz, int cores, int expected)
    {
        var charts = FrameCadence.ForCharts(hz, cores, 16 * GiB);
        Assert.Equal(expected, charts.TargetFps);
        // A tolerância pode antecipar o próximo quadro. Medir um intervalo em regime estável.
        int count = 0;
        for (int i = 0; i < 11 * 165; ++i)
            if (charts.TakeRendering(i / 165d) && i >= 165) ++count;
        Assert.Equal(10 * expected, count);
        Assert.True(charts.TakeRendering(30));
        Assert.False(charts.TakeRendering(30.001));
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

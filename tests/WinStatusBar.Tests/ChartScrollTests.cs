using WinStatusBar.Core.Metrics;
using WinStatusBar.Views.Panels;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class ChartScrollTests
{
    [Theory]
    [InlineData(30, 500)]
    [InlineData(60, 1000)]
    [InlineData(165, 2000)]
    [InlineData(240, 10000)]
    public void IdenticalReadingsMoveOneStepAtAnyFrameRate(int fps, int intervalMs)
    {
        var history = new RingHistory();
        for (int i = 0; i <= 80; i++) history.Add(17, i * intervalMs);
        var frame = history.ChartSnapshot();
        var scroll = new ChartScroll();
        scroll.Update(frame, 0, 80 * intervalMs);
        int frames = fps * intervalMs / 1000;
        for (int i = 0; i <= frames; i++)
        {
            double now = (double)i / fps;
            // Atualizar a legenda ou redimensionar o painel não reinicia a curva.
            scroll.Update(frame, now, 80 * intervalMs + (long)(now * 1000));
            Assert.Equal(1 - (double)i / frames, scroll.Remaining(now), 8);
        }
        history.Add(17, 81 * intervalMs);
        scroll.Update(history.ChartSnapshot(), intervalMs / 1000d, 81 * intervalMs);
        Assert.Equal(1, scroll.Remaining(intervalMs / 1000d));
        Assert.Equal(60, history.Snapshot().Length);
    }

    [Fact]
    public void AFullMinuteKeepsTheOutgoingCurveUntilTheWholeBatchHasScrolled()
    {
        var rates = new RateHistory();
        for (int i = 0; i <= 70; i++) rates.Add(i, i * 1000);
        rates.Add(80, 80000);
        var frame = rates.ChartSnapshot();
        Assert.Equal(10, frame.BatchSize);
        Assert.Equal(10_000, frame.IntervalMs);
        Assert.Equal(60, rates.Snapshot().Length);
        Assert.Equal(21, rates.Snapshot()[0]);
        Assert.Equal(11, frame.Values[^(60 + 10)]);
        Assert.Equal(rates.Snapshot(), frame.Values[^60..]);
        var scroll = new ChartScroll();
        scroll.Update(frame, 0, 80000);
        Assert.Equal(10, scroll.Remaining(0));
        Assert.Equal(6.75, scroll.Remaining(3.25));
        Assert.Equal(0, scroll.Remaining(10));
        Assert.True(scroll.Expired(11));
    }

    [Fact]
    public void HalfSecondNotificationsOnlyAdvanceCompleteSeconds()
    {
        var rates = new RateHistory();
        rates.Add(3, 0);
        rates.Add(6, 500);
        Assert.Equal(1, rates.ChartSnapshot().Sequence);
        rates.Add(8, 1000);
        var scroll = new ChartScroll();
        scroll.Update(rates.ChartSnapshot(), 1, 1000);
        rates.Add(9, 1500);
        scroll.Update(rates.ChartSnapshot(), 1.5, 1500);
        Assert.Equal(.5, scroll.Remaining(1.5));
        Assert.Equal([3d, 7d], rates.Snapshot());
    }

    [Fact]
    public void FractionalPollsScrollOneSecondPerSecondAcrossUnevenBatches()
    {
        var rates = new RateHistory();
        var scroll = new ChartScroll();
        for (int ms = 0; ms <= 30_000; ms += 1500)
        {
            rates.Add(4, ms);
            if (ms < 6000) continue;
            double now = ms / 1000d;
            scroll.Update(rates.ChartSnapshot(), now, ms);
            double left = scroll.Remaining(now);
            Assert.Equal(1.5, left - scroll.Remaining(now + 1.5), 8);
        }
    }

    [Fact]
    public void EarlyArrivalAndSkippedFramesDoNotMoveOldPointsBackwards()
    {
        var history = new RingHistory();
        var scroll = new ChartScroll();
        history.Add(1, 0);
        history.Add(2, 1000);
        scroll.Update(history.ChartSnapshot(), 1, 1000);
        double position = scroll.Remaining(1.9);
        history.Add(3, 1900);
        scroll.Update(history.ChartSnapshot(), 1.9, 1900);
        Assert.Equal(position, scroll.Remaining(1.9) - 1, 8);
        Assert.InRange(scroll.Remaining(2.4), 0.01, .55);
        Assert.Equal(0, scroll.Remaining(50));
    }

    [Fact]
    public void DashedTraceRetainsTheLengthOfDiscardedSegments()
    {
        Assert.Equal(8, ChartScroll.SegmentLength(8, 0));
        double sloped = ChartScroll.SegmentLength(8, 6);
        Assert.InRange(sloped, 10.1, 10.5);
        Assert.Equal(sloped, ChartScroll.SegmentLength(8, -6));
    }

    [Fact]
    public void PausingAfterTheLastMeasurementDoesNotReplayStaleData()
    {
        var rates = new RateHistory();
        rates.Add(12, 0);
        rates.Add(15, 1000);
        var scroll = new ChartScroll();
        scroll.Update(rates.ChartSnapshot(), 0, 35000);
        Assert.Equal(0, scroll.Remaining(0));
        Assert.True(scroll.Expired(0));
        rates.Add(18, 35000);
        scroll.Update(rates.ChartSnapshot(), 0, 35000);
        Assert.True(scroll.Expired(0));
        rates.Add(20, 100000);
        scroll.Update(rates.ChartSnapshot(), 65, 100000);
        Assert.True(scroll.Expired(65));
        Assert.Equal([20d], rates.ChartSnapshot().Values);
    }

    [Fact]
    public void ReopenUsesCurrentPhaseAndAnAdapterChangeDropsTheOldTrace()
    {
        var gpu = new RingHistory();
        gpu.Add(3, 0);
        gpu.Add(9, 2000);
        var scroll = new ChartScroll();
        scroll.Update(gpu.ChartSnapshot(), 4, 3500);
        Assert.Equal(.25, scroll.Remaining(4));
        scroll.Reset();
        Assert.True(scroll.Expired(4));
        gpu.Clear();
        gpu.Add(2, 8000);
        scroll.Update(gpu.ChartSnapshot(), 8, 8000);
        Assert.True(scroll.Expired(8));
        Assert.Equal([2d], gpu.ChartSnapshot().Values);
        gpu.Add(5, 10000);
        scroll.Update(gpu.ChartSnapshot(), 10, 10000);
        Assert.Equal(.5, scroll.Remaining(11));
    }
}

using WinStatusBar.Core.Metrics;
using WinStatusBar.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class MonitoringWindowTests
{
    [Fact]
    public void CpuChartUsesTheValueSelectedByTheBar()
    {
        using var history = new CpuCoreHistory(includeCores: false);
        history.SampleTotal(4, 0);
        history.SampleTotal(72, 10000);
        Assert.Equal(72, history.TotalSnapshot()[^1]);
        Assert.Equal(11, history.TotalSnapshot().Length);
        Assert.Empty(history.Snapshot());
        Assert.True(history.ProcessCount > 0);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(1000)]
    [InlineData(10000)]
    public void RatesShowTheLastMinuteForAnyInterval(int step)
    {
        var history = new RateHistory();
        history.Add(500, 0);
        for (int ms = step; ms <= 60000; ms += step)
            history.Add(ms <= 30000 ? 2 : 4, ms);
        double[] values = history.Snapshot();
        Assert.Equal(60, values.Length);
        Assert.All(values[..30], value => Assert.Equal(2, value));
        Assert.All(values[30..], value => Assert.Equal(4, value));
    }

    [Fact]
    public void RatesRespectElapsedTimeAndDiscardSleep()
    {
        var history = new RateHistory();
        history.Add(9, 0);
        history.Add(2, 250);
        history.Add(6, 1000);
        Assert.Equal(5, history.Snapshot()[^1]);
        history.Add(1, 120000);
        Assert.Equal([1d], history.Snapshot());
    }

    [Fact]
    public void PendingItemsStayWithinBothLimitsAndDrainInOrder()
    {
        var pending = new PendingCaptures<string>(maxCount: 2, maxBytes: 10);
        pending.Add("a", 1);
        pending.Add("b", 3);
        pending.Add("c", 4);
        Assert.Equal(["b", "c"], pending.Drain());
        pending.Add("a", 7);
        pending.Add("b", 5);
        pending.Add("huge", 11);
        Assert.Equal(["b"], pending.Drain());
        Assert.Empty(pending.Drain());
    }
}

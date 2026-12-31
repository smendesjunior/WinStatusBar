using WinStatusBar.Core.Metrics;
using Xunit;

namespace WinStatusBar.Tests;

public class HardwareCacheTests
{
    [Fact]
    public async Task ThreeConsumersShareOneReadUntilHardwareChanges()
    {
        int calls = 0;
        var cache = new HardwareCache<int>(TimeSpan.FromMinutes(1));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<int> Read()
        {
            int value = ++calls;
            await release.Task;
            return value;
        }
        var pending = Enumerable.Range(0, 3).Select(_ => cache.GetAsync(Read)).ToArray();
        release.SetResult();
        Assert.All(await Task.WhenAll(pending), n => Assert.Equal(1, n));
        Assert.Equal(1, await cache.GetAsync(Read));
        HardwareCache.Invalidate();
        Assert.Equal(2, await cache.GetAsync(Read));
    }

    [Theory]
    [InlineData(500)]
    [InlineData(1000)]
    [InlineData(10000)]
    public void InstantReadingsCoverOneMinuteWithoutInventingSamples(int step)
    {
        var history = new RingHistory();
        for (int ms = 0; ms <= 60_000; ms += step) history.AddInstant(ms, ms);
        var values = history.Snapshot();
        Assert.Equal(60, values.Length);
        Assert.Equal(60_000, values[^1]);
        Assert.Equal(step == 10000 ? 6 : 60, values.Count(double.IsFinite));
        history.AddInstant(20, 90000);
        Assert.All(history.Snapshot()[^30..^1], d => Assert.True(double.IsNaN(d)));
        Assert.True(history.ChartSnapshot().PerSecond);
        history.AddInstant(null, 91000);
        Assert.True(double.IsNaN(history.Snapshot()[^1]));
    }
}

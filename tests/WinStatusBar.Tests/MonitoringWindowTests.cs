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
    public void TemperatureSamplingNeverWaitsInTheMetricsLoop()
    {
        // O projeto de testes não carrega o WinUI. Confira onde o laço agenda, publica e libera a leitura.
        string hub = RepoSource.Read("src", "WinStatusBar", "Services", "MonitoringHub.cs");
        string loop = ApiResumeSourceTests.Body(hub, "private async Task LoopAsync(");
        int start = loop.IndexOf("if (s.ShowTemperatures &&", StringComparison.Ordinal);
        int end = loop.IndexOf("if (s.LocalEnabled &&", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        string block = loop[start..end];
        int schedule = block.IndexOf("_ = _workers.Run(async ct =>", StringComparison.Ordinal);
        Assert.True(schedule > 0);
        Assert.Contains("_temperatureGate.Wait(0)", block[..schedule]);
        Assert.DoesNotContain("await ", block[..schedule]);
        Assert.DoesNotContain("LastTemperature = null", block);
        Assert.Contains("await temperatures.SampleAsync(adapter, ct)", block[schedule..]);
        Assert.Contains("finally { _temperatureGate.Release(); }", block);
        string publish = block[block.IndexOf("_temperatureUpdates.Post(", StringComparison.Ordinal)..];
        Assert.Contains("ct.IsCancellationRequested", publish);
        Assert.Contains("version != Volatile.Read(ref _temperatureVersion)", publish);
        Assert.Contains("!_settings.Current.ShowTemperatures", publish);
        Assert.Contains("adapter?.Luid != LastGpu?.Adapter?.Luid", publish);
        Assert.Contains("LastTemperature = t;", publish);
        string manual = ApiResumeSourceTests.Body(hub, "public async Task RefreshTemperaturesAsync(");
        Assert.Contains("await _temperatureGate.WaitAsync(ct)", manual);
        Assert.Contains("finally { _temperatureGate.Release(); }", manual);
    }

    [Fact]
    public async Task SlowSensorLeavesThePreviousReadingAvailableAndNetworkHistoryAdvances()
    {
        // Mesmo protocolo de uma vaga, com sensor controlado e relógio sintético, sem ler hardware.
        using var gate = new SemaphoreSlim(1, 1);
        var sensor = new TaskCompletionSource<TemperatureSample>(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = new TemperatureSample(42, 38);
        var current = previous;
        var network = new RateHistory();
        Assert.True(gate.Wait(0));
        async Task ReadAsync()
        {
            try { current = HardwareSensors.Apply(await sensor.Task, null, null); }
            finally { gate.Release(); }
        }
        var pending = ReadAsync();
        for (int ms = 0; ms <= 20000; ms += 1000)
        {
            network.Add(ms, ms);
            Assert.False(gate.Wait(0));
            Assert.Same(previous, current);
        }
        Assert.Equal(21, network.Snapshot().Length);
        var manual = gate.WaitAsync();
        Assert.False(manual.IsCompleted);
        sensor.SetResult(new TemperatureSample(48, 41));
        await Task.WhenAll(pending, manual).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(48d, current.Cpu);
        gate.Release();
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

using System.Diagnostics;
using WinStatusBar.Core.Metrics;
using Xunit;

namespace WinStatusBar.Tests;

public class GpuAuditTests
{
    private static readonly GpuAdapterInfo A = new("NVIDIA Test", 0x10de, 1, 6UL << 30, 8UL << 30, false)
        { DeviceId = @"PCI\VEN_10DE\A" };
    private static readonly GpuAdapterInfo B = A with { DeviceId = @"PCI\VEN_10DE\B", Luid = 2 };

    [Fact]
    public void DevicePreferenceSurvivesNewLuidAndAdapterOrder()
    {
        var moved = B with { Luid = 7 };
        Assert.Same(B, GpuMetricsProvider.Choose([A, B], B.SelectionKey));
        Assert.Same(moved, GpuMetricsProvider.Choose([moved, A], B.SelectionKey));
        Assert.Same(A, GpuMetricsProvider.Choose([A], A.Name));
        Assert.NotEqual(A.SelectionKey, B.SelectionKey);
        Assert.NotEqual(A.DisplayName([A, B]), B.DisplayName([A, B]));
        Assert.Equal(A.Name, A.DisplayName([A]));
        Assert.Equal(A.DeviceId, GpuDetails.DeviceIdFromPath(@"\\?\PCI#VEN_10DE#A#{identifier}"));
        Assert.False(GpuDetails.Matches(A, B.Name, B.DeviceId));
        Assert.True(GpuDetails.Matches(A, "New driver name", A.DeviceId));
        Assert.False(GpuDetails.Matches(A with { DeviceId = null, AmbiguousName = true }, B.Name, B.DeviceId));
    }

    [Fact]
    public void NvidiaCacheIsFilteredForThisAdapterEvenOnAHit()
    {
        const string data = "NVIDIA Test, 60\nNVIDIA B, 80\n";
        var other = B with { Name = "NVIDIA B" };
        Assert.Equal(60, TemperatureProvider.NvidiaReading(data, A));
        Assert.Equal(80, TemperatureProvider.NvidiaReading(data, other));
        Assert.Null(TemperatureProvider.NvidiaReading(data, A with { AmbiguousName = true }));
        Assert.Null(TemperatureProvider.NvidiaReading(data + "NVIDIA Test, 70\n", A));
        Assert.Null(TemperatureProvider.NvidiaReading(data, A with { VendorId = 0x8086 }));
    }

    [Fact]
    public void EngineCounterRestartsAfterFailureResetOrNewProcess()
    {
        long second = Stopwatch.Frequency;
        var counter = new GpuKernelStats.RuntimeCounter();
        Assert.Null(counter.Observe(0, 0, 1));
        Assert.Equal(50, counter.Observe(5000000, second, 1));
        Assert.Null(counter.Observe(null, 3 * second, 1));
        Assert.Null(counter.Observe(20000000, 4 * second, 1));
        Assert.Equal(40, counter.Observe(24000000, 5 * second, 1));
        Assert.Null(counter.Observe(25000000, 6 * second, 2));
        Assert.Null(counter.Observe(0, 7 * second, 2));
        Assert.Equal(20, counter.Observe(2000000, 8 * second, 2));
    }

    [Fact]
    public void FailedAdapterProbeRetriesWithoutTopologyChange()
    {
        int attempts = 0;
        long now = 0;
        using var kernel = new GpuKernelStats(() => [], _ => ++attempts == 1 ? 0 : 2, () => now);
        Assert.False(kernel.Supports(1));
        Assert.False(kernel.Supports(1));
        Assert.Equal(1, attempts);
        now = 60000;
        Assert.True(kernel.Supports(1));
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void MixedKernelAndPdhUseEachNodeOnlyOnce()
    {
        string one = A.LuidKey + "_phys_0_eng_0_engtype_3D";
        string two = A.LuidKey + "_phys_0_eng_1_engtype_Copy";
        string other = B.LuidKey + "_phys_0_eng_0_engtype_3D";
        var pdh = new KeyValuePair<string, double>[] { new("pid_1_" + one, 90), new("pid_2_" + two, 60), new("pid_1_" + other, 99) };
        var merged = GpuMetricsProvider.MergeEngines(A.LuidKey, [new(one, 20)], pdh);
        Assert.Equal(60, GpuMetricsProvider.ComputeEngineUtilization(merged, A.LuidKey));
        Assert.Equal(20, GpuMetricsProvider.EngineTypeUtilization(merged, A.LuidKey)["3D"]);
        Assert.Equal(99, GpuMetricsProvider.ComputeEngineUtilization(GpuMetricsProvider.MergeEngines(B.LuidKey, [], pdh), B.LuidKey));
        Assert.Null(GpuMetricsProvider.ComputeEngineUtilization(GpuMetricsProvider.MergeEngines(B.LuidKey, [], []), B.LuidKey));
    }
}

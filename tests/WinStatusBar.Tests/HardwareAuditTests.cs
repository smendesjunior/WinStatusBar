using WinStatusBar.Core.Metrics;
using WinStatusBar.Core.Integration;
using WinStatusBar.Core.Ipc;
using Xunit;

namespace WinStatusBar.Tests;

public class HardwareAuditTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CpuSensorIdentityIsIndependentOfDisplayLanguage()
    {
        using var scope = TranslationScope.With(new Dictionary<string, string>
        {
            ["CPU Proximity"] = "Proximité", ["CPU Package"] = "Boîtier"
        });
        Assert.Equal(45, TemperatureProvider.SelectCpu([new("CPU Proximity", 45, false), new("CPU Package", 60, true)])?.Value);
        Assert.Equal(60, TemperatureProvider.SelectCpu([new("Core", 80, true), new("CPU Package", 60, true)])?.Value);
    }

    [Fact]
    public void WindowsLoadKeepsItsSourceWhenOnlyClockIsReplaced()
    {
        var hw = HardwareSensors.Summarize([new("Cpu", "A", "Clock", "Core #1", 4000)], true, Now);
        var result = HardwareSensors.Apply(new CpuSample(40, 3, "A", 4, "Windows"), hw);
        Assert.Equal(40, result.UsagePercent);
        Assert.Equal(4, result.CurrentGHz);
        Assert.Equal("Windows", result.Source);
        Assert.Equal(HardwareReading.SourceName, result.FrequencySource);
        Assert.Equal(Now, result.FrequencyObservedAt);
    }

    [Fact]
    public void StartupDeadlineAllowsFallbackAndRecoversOnFirstMeasurement()
    {
        var startup = new HardwareStartup();
        var starting = HardwareSensors.Summarize([], false, Now) with { Starting = true };
        Assert.True(startup.Observe(starting, 0).Starting);
        var degraded = startup.Observe(starting, 32000);
        Assert.False(degraded.Starting);
        Assert.True(degraded.Degraded);
        var cpu = new CpuSample(40, 3, "A", 4, "Windows");
        Assert.Same(cpu, HardwareSensors.Apply(cpu, degraded));
        Assert.False(startup.Observe(starting with { Starting = false, CpuLoadPercent = 21 }, 33000).Degraded);
        Assert.True(startup.Observe(starting, 34000).Starting);
    }

    [Fact]
    public void ReaderRetentionKeepsActiveRecentAndUnrecognizedFolders()
    {
        var versions = new[] {
            ("AAAAAAAAAAAAAAAA", Now.AddDays(-90)), ("BBBBBBBBBBBBBBBB", Now.AddDays(-80)),
            ("CCCCCCCCCCCCCCCC", Now.AddDays(-60)), ("DDDDDDDDDDDDDDDD", Now.AddHours(-1)),
            ("OTHER", Now.AddDays(-120))
        };
        var obsolete = SensorPermissionTask.ObsoleteVersions(versions, ["AAAAAAAAAAAAAAAA", "BBBBBBBBBBBBBBBB"], Now);
        Assert.Equal(["CCCCCCCCCCCCCCCC"], obsolete);
    }

    [Fact]
    public void TwoPackagesKeepWindowsTotalAndUseHottestPackage()
    {
        var hw = HardwareSensors.Summarize([
            new("Cpu", "A", "Load", "CPU Total", 10, "/cpu/0"),
            new("Cpu", "A", "Load", "CPU Total", 90, "/cpu/1"),
            new("Cpu", "A", "Temperature", "CPU Package", 60, "/cpu/0"),
            new("Cpu", "A", "Temperature", "CPU Package", 80, "/cpu/1")
        ], true, Now);
        Assert.Equal(40, HardwareSensors.Apply(new CpuSample(40, 3, "A", 4, "Windows"), hw).UsagePercent);
        Assert.Equal(80, hw.CpuCelsius);
        Assert.Contains("max", hw.CpuTemperatureSensor, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(-1d)]
    [InlineData(double.NaN)]
    [InlineData(double.MaxValue)]
    [InlineData(80000d)]
    public void InvalidMemorySensorsKeepBothWindowsValues(double value)
    {
        var adapter = new GpuAdapterInfo("A", 0, 1, 8UL << 30, 16UL << 30, false);
        var sample = new GpuSample(adapter, 100, 200, 10, [adapter]);
        var hw = HardwareSensors.Summarize([
            new("GpuNvidia", "A", "SmallData", "GPU Memory Used", value),
            new("GpuNvidia", "A", "SmallData", "D3D Shared Memory Used", value)
        ], true, Now);
        var result = HardwareSensors.Apply(sample, hw);
        Assert.Equal(100UL, result.DedicatedUsedBytes);
        Assert.Equal(200UL, result.SharedUsedBytes);
        var invalid = hw with { Gpus = [new("A", null, null, value, value, null)] };
        Assert.Equal(100UL, HardwareSensors.Apply(sample, invalid).DedicatedUsedBytes);
    }

    [Fact]
    public void RegressingCpuCountersStartANewBaseline()
    {
        var times = new CpuMetricsProvider.SystemTimes();
        Assert.Null(times.Observe(10, 40, 0));
        Assert.Equal(50, times.Observe(15, 50, 0));
        Assert.Null(times.Observe(1, 60, 0));
        Assert.Null(times.Observe(1, 60, 0));
        Assert.Equal(75, times.Observe(6, 80, 0));
    }

    [Fact]
    public void MixedModulesAndZeroConfiguredClockAreReported()
    {
        Assert.Equal("3200 / 4800 MT/s", RamMetricsProvider.ModuleSpeeds([(0, 3200), (4800, 5600)]));
        Assert.Equal("3200 / — MT/s", RamMetricsProvider.ModuleSpeeds([(0, 3200), (0, 0)]));
        Assert.Equal("3200 MT/s", RamMetricsProvider.ModuleSpeeds([(3200, 0), (3200, 4800)]));
    }

    [Fact]
    public void UnknownRamAndPartialStandbyAreNeverCountedAsZero()
    {
        Assert.False(new RamSample(0, 0, 100, 0).IsValid);
        Assert.False(new RamSample(10, 11, 100, 0).IsValid);
        Assert.Null(RamMetricsProvider.StandbyBytes([1, null, null]));
        Assert.Null(RamMetricsProvider.StandbyBytes([1, 2, -1]));
        Assert.Equal(6, RamMetricsProvider.StandbyBytes([1, 2, 3]));
    }

    [Fact]
    public void CpuOverflowAndImpossibleIdleAreUnknown()
    {
        Assert.Null(CpuMetricsProvider.ComputeUsage(0, ulong.MaxValue, 10));
        Assert.Null(CpuMetricsProvider.ComputeUsage(11, 10, 2));
    }
}

public class BatteryAuditTests
{
    private static string Report(string scan = "2026-11-06T10:30:00Z", string charge = "40000", string discharge = "10000") => $"""
        <BatteryReport xmlns="http://schemas.microsoft.com/battery/2012">
          <ReportInformation><ScanTime>{scan}</ScanTime></ReportInformation>
          <RecentUsage>
            <UsageEntry Timestamp="2026-11-06T10:00:00Z" Duration="36000000000" Ac="0" EntryType="Active" ChargeCapacity="{charge}" FullChargeCapacity="50000" Discharge="{discharge}" />
          </RecentUsage>
        </BatteryReport>
        """;

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("???")]
    [InlineData("-1")]
    public void BadCapacityOrDischargeNeverProduceSyntheticPercentages(string value)
    {
        Assert.Empty(WindowsBatteryReport.Parse(Report(charge: value)).Spans);
        Assert.Empty(WindowsBatteryReport.Parse(Report(discharge: value == "-1" ? "1e99" : value)).Spans);
    }

    [Fact]
    public void InvalidReportDateCannotReachChart()
    {
        Assert.Throws<FormatException>(() => WindowsBatteryReport.Parse(Report(scan: "bad")));
        Assert.Throws<FormatException>(() => WindowsBatteryReport.Parse(Report(scan: "0001-01-01T00:00:00Z")));
    }

    [Fact]
    public void MixedBatteryBinKeepsChargingTimeAndGapSeparate()
    {
        var t = DateTimeOffset.UnixEpoch;
        var report = new WindowsBatteryReport(t.AddMinutes(30), [
            new(t, t.AddMinutes(28), 80, 70, false, "Active"),
            new(t.AddMinutes(29), t.AddMinutes(30), 70, 72, true, "Active")]);
        var bin = report.Summarize(t, report.Generated);
        Assert.Equal(TimeSpan.FromMinutes(1), bin.Charging);
        Assert.Equal(TimeSpan.FromMinutes(29), bin.Covered);
        Assert.True(bin.Mixed);
        Assert.False(bin.OnlyCharging);
        Assert.Null(report.Summarize(t.AddMinutes(28), t.AddMinutes(29)).Percent);
        Assert.True(report.Summarize(t.AddMinutes(29), t.AddMinutes(30)).OnlyCharging);
    }

    [Fact]
    public void AcDischargeRequiresConsecutiveReadingsAndValidPower()
    {
        var provider = new BatteryMetricsProvider();
        BatterySample Read(int? rate, byte ac = 1) =>
            provider.Observe(ac, 0, 50, uint.MaxValue, false, 50000, 25000, rate);
        Assert.False(Read(-20000).DischargingOnAc);
        var sustained = Read(-20000);
        Assert.True(sustained.DischargingOnAc);
        Assert.Equal(TimeSpan.FromHours(1.25), sustained.Remaining);
        Assert.False(Read(0).DischargingOnAc);
        Assert.False(Read(-20000).DischargingOnAc);
        Assert.False(Read(20000).DischargingOnAc);
        Assert.False(Read(null).DischargingOnAc);
        Assert.False(Read(-20000, 0).DischargingOnAc);
        Assert.False(Read(-20000, 255).DischargingOnAc);
    }

    [Fact]
    public void MultiBatteryDetailsKeepZeroAndDistinctHealth()
    {
        static Dictionary<string, object?> Row(string id, string field, int n) => new() { ["InstanceName"] = id, [field] = n };
        var details = BatteryMetricsProvider.BuildDetails(
            [Row("A", "DesignedCapacity", 10000), Row("B", "DesignedCapacity", 20000), Row("C", "DesignedCapacity", 10000)],
            [Row("B", "FullChargedCapacity", 14000), Row("A", "FullChargedCapacity", 9500)],
            [Row("A", "CycleCount", 0), Row("B", "CycleCount", 42)]);
        Assert.Contains(("Saúde estimada (1)", "95%"), details);
        Assert.Contains(("Saúde estimada (2)", "70%"), details);
        Assert.Contains(("Ciclos de carga (1)", "0"), details);
        Assert.Contains(("Ciclos de carga (2)", "42"), details);
        Assert.DoesNotContain(details, r => r.Label == "Ciclos de carga (3)");
    }

    [Theory]
    [InlineData(-1, -1)]
    [InlineData(0, -1)]
    [InlineData(1, 0)]
    [InlineData(100, 7)]
    public void SysBattZeroHasNoFill(int percent, int expected) =>
        Assert.Equal(expected, BatteryVisualStates.FillLevel(percent, 8) ?? -1);

    [Fact]
    public void HalfIntervalUsesHalfOfDischarge()
    {
        var span = Assert.Single(WindowsBatteryReport.Parse(Report()).Spans);
        Assert.Equal(80, span.Percent);
        Assert.Equal(70, span.EndPercent);
    }
}

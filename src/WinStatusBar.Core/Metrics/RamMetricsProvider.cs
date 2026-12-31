using System.Runtime.InteropServices;
using static WinStatusBar.Core.Interop.NativeMethods;

namespace WinStatusBar.Core.Metrics;

/// <summary>Memória física via GlobalMemoryStatusEx: Utilizada = ullTotalPhys − ullAvailPhys (igual ao "Em uso" do Gerenciador de Tarefas).</summary>
public sealed class RamMetricsProvider : ISystemMetricsProvider<RamSample>
{
    private readonly ulong _installed;
    private RamSample? _lastGood;

    public static string ModuleSpeeds(IEnumerable<(uint Configured, uint Rated)> modules)
    {
        var speeds = modules.Select(m => m.Configured > 0 ? m.Configured : m.Rated).Distinct().Order().ToArray();
        if (!speeds.Any(s => s > 0)) return "—";
        string measured = string.Join(" / ", speeds.Where(s => s > 0));
        return measured + (speeds.Contains(0u) ? " / —" : "") + " MT/s";
    }

    public static double? StandbyBytes(IEnumerable<double?> readings)
    {
        var parts = readings.ToArray();
        if (parts.Length != 3 || parts.Any(v => v is not >= 0 || !double.IsFinite(v.Value))) return null;
        return parts.Sum();
    }

    public RamMetricsProvider()
    {
        _installed = GetPhysicallyInstalledSystemMemory(out var kb) ? kb * 1024 : 0;
    }

    public RamSample Sample()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0 || status.ullAvailPhys > status.ullTotalPhys)
            return _lastGood is { } last ? last with { IsStale = true } : new RamSample(0, 0, _installed, 0);
        return _lastGood = new RamSample(status.ullTotalPhys, status.ullAvailPhys, _installed, status.dwMemoryLoad)
            { ObservedAt = DateTimeOffset.UtcNow };
    }

    public void Dispose() { }
}

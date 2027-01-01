namespace WinStatusBar.Core.Metrics;

public interface ISystemMetricsProvider<out T> : IDisposable
{
    /// <summary>Amostra imediata. Deve ser chamada periodicamente pelo agendador central (não cria timers próprios).</summary>
    T Sample();
}

public sealed record CpuSample(double? UsagePercent, double? CurrentGHz, string ProcessorName, int LogicalProcessors, string Source, double? PeakCoreGHz = null)
{
    // Source descreve o uso, que pode ter origem diferente dos clocks e do tempo ocioso.
    public string? FrequencySource { get; init; }
    public string? PeakSource { get; init; }
    public double? IdlePercent { get; init; }
    public DateTimeOffset? UsageObservedAt { get; init; }
    public DateTimeOffset? FrequencyObservedAt { get; init; }
}

public sealed record RamSample(ulong TotalBytes, ulong AvailableBytes, ulong InstalledBytes, uint MemoryLoad)
{
    public bool IsValid => TotalBytes > 0 && AvailableBytes <= TotalBytes;
    public bool IsStale { get; init; }
    public string Source { get; init; } = "GlobalMemoryStatusEx";
    public DateTimeOffset? ObservedAt { get; init; }
    public ulong UsedBytes => TotalBytes >= AvailableBytes ? TotalBytes - AvailableBytes : 0;
    public double UsedPercent => TotalBytes == 0 ? 0 : UsedBytes * 100.0 / TotalBytes;
}

public sealed record GpuAdapterInfo(string Name, uint VendorId, long Luid, ulong DedicatedVideoMemory, ulong SharedSystemMemory, bool IsIntegrated)
{
    private static readonly string Session = Guid.NewGuid().ToString("N");
    internal string? DeviceId { get; init; }
    internal bool AmbiguousName { get; init; }
    public string LuidKey => FormatLuid(Luid);

    // Não persistir o identificador PnP em claro. Um LUID sem identidade estável vale só nesta execução.
    public string SelectionKey => DeviceId is { Length: > 0 } id
        ? "pnp:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id.ToUpperInvariant())))
        : AmbiguousName ? $"session:{Session}:{LuidKey}" : Name;

    public string DisplayName(IReadOnlyList<GpuAdapterInfo> adapters)
    {
        if (!adapters.Any(other => other.Luid != Luid && string.Equals(other.Name, Name, StringComparison.OrdinalIgnoreCase))) return Name;
        string key = DeviceId is null ? LuidKey[^8..] : SelectionKey.Substring(4, 8);
        return $"{key} · {Name}";
    }
    public static string FormatLuid(long luid) => $"luid_0x{(uint)(luid >> 32):X8}_0x{(uint)(luid & 0xFFFFFFFF):X8}";
}

public sealed record GpuSample(GpuAdapterInfo? Adapter, ulong? DedicatedUsedBytes, ulong? SharedUsedBytes, double? UtilizationPercent, IReadOnlyList<GpuAdapterInfo> Adapters)
{
    public IReadOnlyDictionary<string, double>? Engines { get; init; }
    public long ObservedMs { get; init; }

    public string? DominantOutside(IEnumerable<string> displayed, long nowMs, long maxAgeMs)
    {
        if (Adapter is null || Engines is null || UtilizationPercent is not > 0 ||
            nowMs < ObservedMs || nowMs - ObservedMs > maxAgeMs ||
            Engines.Values.Any(value => value > UtilizationPercent)) return null;
        var dominant = Engines.Where(p => p.Value == UtilizationPercent).Select(p => p.Key)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (dominant.Intersect(displayed, StringComparer.OrdinalIgnoreCase).Any()) return null;
        return dominant.FirstOrDefault();
    }

    public double? DedicatedPercent => Adapter is null || DedicatedUsedBytes is null || Adapter.DedicatedVideoMemory == 0
        ? null : DedicatedUsedBytes.Value * 100.0 / Adapter.DedicatedVideoMemory;
}

public sealed record NetworkInterfaceInfo(ulong Luid, string Alias, string Description, uint Type, bool IsHardware, bool IsUp, bool IsFilter = false, bool ConnectorPresent = true);

public sealed record NetworkSample(double? UploadBytesPerSec, double? DownloadBytesPerSec, IReadOnlyList<string> ActiveInterfaces, IReadOnlyList<NetworkInterfaceInfo> AllInterfaces)
{
    public string? RequestedInterface { get; init; }
    public IReadOnlyList<NetworkInterfaceInfo> Measured { get; init; } = [];
    public bool Manual => !string.IsNullOrWhiteSpace(RequestedInterface)
        && ActiveInterfaces.Contains(RequestedInterface, StringComparer.OrdinalIgnoreCase);
    public bool Fallback => !string.IsNullOrWhiteSpace(RequestedInterface) && !Manual;
    public NetworkInterfaceInfo? Highlight => Measured.OrderByDescending(n => n.Type == 71)
        .ThenByDescending(n => n.Type == 6).ThenBy(n => n.Luid).FirstOrDefault();
}

using WinStatusBar.Core.Interop;
using static WinStatusBar.Core.Interop.NativeMethods;

namespace WinStatusBar.Core.Metrics;

/// <summary>
/// Adaptadores via DXGI (IDXGIFactory1/IDXGIAdapter1::GetDesc1). VRAM total = DedicatedVideoMemory.
/// VRAM em uso (global, todos os processos) = contador "GPU Adapter Memory(luid_*)\Dedicated Usage" do mesmo LUID —
/// a mesma fonte do Gerenciador de Tarefas. Não usa QueryVideoMemoryInfo.CurrentUsage (que é por processo).
/// Utilização 3D/compute = motor mais ocupado, pelo tempo de execução de cada motor no kernel gráfico
/// (<see cref="GpuKernelStats"/>); reserva: maior soma por motor de "GPU Engine(*_luid_*_eng_N_*)\Utilization Percentage".
/// </summary>
public sealed class GpuMetricsProvider : ISystemMetricsProvider<GpuSample>
{
    private const string Dedicated = @"\GPU Adapter Memory(*)\Dedicated Usage";
    private const string Shared = @"\GPU Adapter Memory(*)\Shared Usage";
    private const string Engine = @"\GPU Engine(*)\Utilization Percentage";
    private const string EngineRunningTime = @"\GPU Engine(*)\Running Time";

    private readonly PdhQuery _memory = new();
    private PdhQuery? _engine, _processEngine;
    /// <summary>Uso dos motores pelo kernel gráfico; o PDH "GPU Engine(*)" fica só como reserva (adaptador sem estatísticas).</summary>
    private readonly GpuKernelStats _kernel = new(ReadEngineInstanceNames);
    private List<GpuAdapterInfo> _adapters = new();
    private DateTime _adaptersReadAt;
    private readonly Func<List<GpuAdapterInfo>> _enumerate;
    private readonly Func<bool>? _topologyChanged;
    private IntPtr _factory;
    private int _refreshRequested;

    /// <summary>Chave PnP ou nome legado. Vazio para preferir a GPU dedicada.</summary>
    public string? PreferredAdapter { get; set; }
    public bool MeasureUtilization { get; set; } = true;

    /// <summary>
    /// Última leitura do uso dos motores no formato das instâncias do PDH: pelo kernel gráfico, uma por motor do
    /// adaptador escolhido ("luid_…_eng_N_engtype_X"); pelo PDH (reserva), todas as instâncias, com PID no nome.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, double>>? LastEngineValues { get; private set; }

    public GpuMetricsProvider() : this(EnumerateAdapters, null) { }

    internal GpuMetricsProvider(Func<List<GpuAdapterInfo>> enumerate, Func<bool>? topologyChanged)
    {
        _enumerate = enumerate;
        _topologyChanged = topologyChanged;
        _memory.AddCounter(Dedicated);
        _memory.AddCounter(Shared);
        _memory.Collect();
        RefreshAdapters();
    }

    public IReadOnlyList<GpuAdapterInfo> Adapters => _adapters;

    public void RefreshAdapters()
    {
        if (_topologyChanged is null)
        {
            Release(_factory);
            _factory = IntPtr.Zero;
            CreateDXGIFactory1(IID_IDXGIFactory1, out _factory);
        }
        var adapters = MarkAmbiguity(_enumerate());
        if (!_adapters.SequenceEqual(adapters))
        {
            _adapters = adapters;
            _kernel.Reset();
            _engine?.Dispose(); _engine = null;
            _processEngine?.Dispose(); _processEngine = null;
            LastEngineValues = null;
        }
        _adaptersReadAt = DateTime.UtcNow;
    }

    /// <summary>Nomes das instâncias do contador "GPU Engine" (com o tipo de cada motor), lidos de uma vez só.</summary>
    private static IReadOnlyList<KeyValuePair<string, double>> ReadEngineInstanceNames()
    {
        using var query = new PdhQuery();
        // "Running Time" é um valor bruto: vale já na primeira coleta (o percentual precisa de duas).
        return query.AddCounter(EngineRunningTime) && query.Collect() ? query.GetArray(EngineRunningTime) : [];
    }

    /// <summary>
    /// Uso da GPU pelos processos indicados (o servidor de IA local) em qualquer adaptador: soma dos processos por
    /// motor e o motor mais ocupado. Pelo kernel gráfico quando disponível; senão, pela última leitura do PDH.
    /// </summary>
    public double? ProcessUsage(HashSet<uint> pids)
    {
        return _kernel.ProcessUtilization(_adapters.Select(a => a.Luid).ToList(), pids, () => ReadPdh(ref _processEngine));
    }

    private static IReadOnlyList<KeyValuePair<string, double>> ReadPdh(ref PdhQuery? query)
    {
        if (query is null)
        {
            query = new PdhQuery();
            if (query.AddCounter(Engine) && query.Collect()) return [];
        }
        else if (query.Collect()) return query.GetArray(Engine);
        query.Dispose();
        query = null;
        return [];
    }

    internal static List<KeyValuePair<string, double>> MergeEngines(string luidKey,
        List<KeyValuePair<string, double>> kernel, IReadOnlyList<KeyValuePair<string, double>> fallback)
    {
        var measured = new HashSet<int>();
        foreach (var value in kernel)
            if (GpuKernelStats.TryParseEngine(value.Key, luidKey, out int node, out _)) measured.Add(node);
        foreach (var value in fallback)
            if (GpuKernelStats.TryParseEngine(value.Key, luidKey, out int node, out _) && !measured.Contains(node)
                && double.IsFinite(value.Value)) kernel.Add(value);
        return kernel;
    }

    // Apenas sinaliza: DXGI/PDH continuam serializados pelo laço de amostragem.
    public void RequestAdapterRefresh() => Interlocked.Exchange(ref _refreshRequested, 1);

    private static List<GpuAdapterInfo> MarkAmbiguity(List<GpuAdapterInfo> adapters) =>
        adapters.Select(a => a with { AmbiguousName = adapters.Any(b =>
            b.Luid != a.Luid && a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase)) }).ToList();

    public static List<GpuAdapterInfo> EnumerateAdapters()
    {
        var list = new List<GpuAdapterInfo>();
        if (CreateDXGIFactory1(IID_IDXGIFactory1, out var factory) < 0 || factory == IntPtr.Zero) return list;
        try
        {
            for (uint i = 0; ; i++)
            {
                int hr = EnumAdapters1(factory, i, out var adapter);
                if (hr == DXGI_ERROR_NOT_FOUND || hr < 0) break;
                try
                {
                    if (GetDesc1(adapter, out var d) < 0) continue;
                    if ((d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0) continue;
                    long luid = ((long)d.LuidHigh << 32) | d.LuidLow;
                    if (list.Any(a => a.Luid == luid)) continue;
                    bool integrated = (ulong)d.DedicatedVideoMemory < 1024UL * 1024 * 1024;
                    string name = d.Description.Trim();
                    list.Add(new GpuAdapterInfo(name, d.VendorId, luid, d.DedicatedVideoMemory, d.SharedSystemMemory, integrated)
                        { DeviceId = GpuDetails.DeviceId(luid) });
                }
                finally { Release(adapter); }
            }
        }
        finally { Release(factory); }
        // Sem correspondência inequívoca, o total do próprio DXGI é a referência mais segura.
        var sizes = DriverMemorySizes();
        return MarkAmbiguity(list).Select(a => !a.AmbiguousName && sizes.TryGetValue(a.Name, out ulong size)
            && size >= a.DedicatedVideoMemory && size < a.DedicatedVideoMemory * 2
            ? a with { DedicatedVideoMemory = size } : a).ToList();
    }

    private static Dictionary<string, ulong> DriverMemorySizes()
    {
        var map = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var sub in cls?.GetSubKeyNames() ?? [])
            {
                try
                {
                    using var k = cls!.OpenSubKey(sub);
                    if (k?.GetValue("DriverDesc") is not string desc) continue;
                    object? v = k.GetValue("HardwareInformation.qwMemorySize");
                    ulong size = v switch { long l when l > 0 => (ulong)l, byte[] b when b.Length >= 8 => BitConverter.ToUInt64(b, 0), _ => 0 };
                    if (!map.TryAdd(desc.Trim(), size)) map[desc.Trim()] = 0;
                }
                catch { }
            }
        }
        catch { }
        return map;
    }

    public static string ResolvePreference(IReadOnlyList<GpuAdapterInfo> adapters, string preferred)
    {
        if (string.IsNullOrWhiteSpace(preferred)) return "";
        var exact = adapters.Where(a => a.Name.Equals(preferred, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 0) exact = adapters.Where(a => a.Name.Contains(preferred, StringComparison.OrdinalIgnoreCase)).ToList();
        return exact.Count == 1 ? exact[0].SelectionKey : preferred;
    }

    public static GpuAdapterInfo? Choose(IReadOnlyList<GpuAdapterInfo> adapters, string? preferred)
    {
        if (adapters.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            var match = adapters.FirstOrDefault(a => a.SelectionKey.Equals(preferred, StringComparison.OrdinalIgnoreCase))
                        ?? adapters.FirstOrDefault(a => a.Name.Equals(preferred, StringComparison.OrdinalIgnoreCase))
                        ?? adapters.FirstOrDefault(a => a.Name.Contains(preferred, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        return adapters.Where(a => !a.IsIntegrated).OrderByDescending(a => a.DedicatedVideoMemory).FirstOrDefault()
               ?? adapters.OrderByDescending(a => a.DedicatedVideoMemory).First();
    }

    public GpuSample Sample()
    {
        bool changed = _topologyChanged?.Invoke() ?? (_factory != IntPtr.Zero && !IsFactoryCurrent(_factory));
        if (Interlocked.Exchange(ref _refreshRequested, 0) != 0 || changed
            || (_topologyChanged is null && _factory == IntPtr.Zero && DateTime.UtcNow - _adaptersReadAt > TimeSpan.FromSeconds(5)))
            RefreshAdapters();
        var adapter = Choose(_adapters, PreferredAdapter);
        if (adapter is null)
        {
            LastEngineValues = null;
            return new GpuSample(null, null, null, null, _adapters);
        }

        ulong? dedicated = null, shared = null;
        if (_memory.Collect())
        {
            dedicated = SumForLuid(_memory.GetArray(Dedicated), adapter.LuidKey);
            shared = SumForLuid(_memory.GetArray(Shared), adapter.LuidKey);
        }

        double? util = null;
        LastEngineValues = null;
        if (MeasureUtilization)
        {
            var engines = _kernel.Engines(adapter) ?? [];
            if (_kernel.NeedsFallback(adapter.Luid, engines.Count))
                MergeEngines(adapter.LuidKey, engines, ReadPdh(ref _engine));
            else if (_engine is not null) { _engine.Dispose(); _engine = null; }
            LastEngineValues = engines;
            util = ComputeEngineUtilization(engines, adapter.LuidKey);
        }
        else if (_engine is not null) { _engine.Dispose(); _engine = null; }

        return new GpuSample(adapter, dedicated, shared, util, _adapters)
        {
            Engines = EngineTypeUtilization(LastEngineValues ?? [], adapter.LuidKey),
            ObservedMs = Environment.TickCount64,
        };
    }

    internal static ulong? SumForLuid(List<KeyValuePair<string, double>> values, string luidKey)
    {
        double sum = 0; bool any = false;
        foreach (var kv in values)
        {
            if (!kv.Key.StartsWith(luidKey, StringComparison.OrdinalIgnoreCase)) continue;
            sum += kv.Value; any = true;
        }
        return any ? (ulong)Math.Max(0, sum) : null;
    }

    /// <summary>Soma a utilização de todos os processos por motor (eng_N) do adaptador e devolve o maior motor (como o Gerenciador de Tarefas).</summary>
    internal static double? ComputeEngineUtilization(IEnumerable<KeyValuePair<string, double>> values, string luidKey)
    {
        var perEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in values)
        {
            int l = kv.Key.IndexOf(luidKey, StringComparison.OrdinalIgnoreCase);
            if (l < 0) continue;
            int e = kv.Key.IndexOf("_eng_", l, StringComparison.OrdinalIgnoreCase);
            if (e < 0) continue;
            int end = kv.Key.IndexOf('_', e + 5);
            string engine = end > 0 ? kv.Key[e..end] : kv.Key[e..];
            perEngine[engine] = perEngine.GetValueOrDefault(engine) + kv.Value;
        }
        if (perEngine.Count == 0) return null;
        return Math.Clamp(perEngine.Values.Max(), 0, 100);
    }

    /// <summary>
    /// Utilização por tipo de motor do adaptador (3D, Copy, VideoDecode…), como os gráficos do Gerenciador de Tarefas:
    /// soma de todos os processos por motor físico (eng_N) e, por tipo, o motor mais ocupado.
    /// </summary>
    public static Dictionary<string, double> EngineTypeUtilization(IEnumerable<KeyValuePair<string, double>> values, string luidKey)
    {
        var perEngine = new Dictionary<string, (string Type, double Sum)>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in values)
        {
            int l = kv.Key.IndexOf(luidKey, StringComparison.OrdinalIgnoreCase);
            if (l < 0) continue;
            int e = kv.Key.IndexOf("_eng_", l, StringComparison.OrdinalIgnoreCase);
            int t = kv.Key.IndexOf("_engtype_", l, StringComparison.OrdinalIgnoreCase);
            if (e < 0) continue;
            int end = kv.Key.IndexOf('_', e + 5);
            string engine = end > 0 ? kv.Key[e..end] : kv.Key[e..];
            string type = t < 0 ? "" : kv.Key[(t + 9)..].Trim();
            var cur = perEngine.GetValueOrDefault(engine, (type, 0));
            perEngine[engine] = (type, cur.Sum + kv.Value);
        }
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (type, sum) in perEngine.Values)
            result[type] = Math.Max(result.GetValueOrDefault(type), Math.Clamp(sum, 0, 100));
        return result;
    }

    public void Dispose() { _memory.Dispose(); _engine?.Dispose(); _processEngine?.Dispose(); _kernel.Dispose(); Release(_factory); _factory = IntPtr.Zero; }
}

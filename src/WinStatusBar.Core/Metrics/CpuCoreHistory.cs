using WinStatusBar.Core.Interop;

namespace WinStatusBar.Core.Metrics;

/// <summary>
/// Histórico contínuo (60 s) por processador lógico e contagens do sistema para o painel da CPU.
/// Amostrado no mesmo laço da barra, com a mesma métrica (% Processor Utility), então o painel já abre
/// com gráficos preenchidos e mostra os mesmos números da barra. Uma única instância para todos os monitores.
/// </summary>
public sealed class CpuCoreHistory : IDisposable
{
    public const int Capacity = 60;
    private const string Cores = @"\Processor Information(*)\% Processor Utility";
    // Processos, threads e handles vêm de GetPerformanceInfo: os contadores "\System\Processes|Threads" e
    // "\Process(_Total)\Handle Count" percorrem todos os processos e threads a cada coleta (~11 ms de CPU por segundo,
    // medido em 10/11/2026 com 520 processos e 8.300 threads), só para o painel mostrar três números.
    private readonly PdhQuery? _pdh;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Queue<double>> _history = new();
    private string[] _order = [];
    private readonly RingHistory _total = new();

    /// <summary>Uso total da CPU nos últimos 60 s (mais antigo primeiro).</summary>
    public double[] TotalSnapshot() => _total.Snapshot();
    public ChartHistory TotalChartSnapshot() => _total.ChartSnapshot();

    public sealed record SystemCounts(uint Processes, uint Threads, uint Handles);
    private volatile SystemCounts? _counts;
    public SystemCounts? Counts => _counts;
    public double? ProcessCount => Counts?.Processes;
    public double? ThreadCount => Counts?.Threads;
    public double? HandleCount => Counts?.Handles;
    private readonly Func<SystemCounts?> _readCounts;

    public CpuCoreHistory() : this(true) { }

    public CpuCoreHistory(bool includeCores) : this(includeCores, ReadCounts) { }

    internal CpuCoreHistory(bool includeCores, Func<SystemCounts?> readCounts)
    {
        _readCounts = readCounts;
        if (!includeCores) return;
        _pdh = new();
        _pdh.AddCounter(Cores);
        _pdh.Collect();
    }

    /// <summary>Reaproveita a medição final da barra, inclusive no modo de sensores de hardware.</summary>
    public void SampleTotal(double? percent, long nowMs)
    {
        lock (_gate)
        {
            UpdateCounts();
            _total.AddInstant(percent is double value ? Math.Clamp(value, 0, 100) : null, nowMs);
        }
    }

    private void UpdateCounts()
    {
        try { _counts = _readCounts(); }
        catch (Exception) { _counts = null; }
    }

    private static SystemCounts? ReadCounts()
    {
        var info = new NativeMethods.PERFORMANCE_INFORMATION { cb = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.PERFORMANCE_INFORMATION>() };
        return NativeMethods.GetPerformanceInfo(ref info, info.cb)
            ? new(info.ProcessCount, info.ThreadCount, info.HandleCount) : null;
    }

    public void Sample()
    {
        lock (_gate)
        {
            UpdateCounts();
            if (_pdh is null || !_pdh.Collect()) return;
            var all = _pdh.GetArray(Cores);
            // Instâncias "grupo,índice"; ignora totais ("_Total" e "0,_Total").
            var cores = all.Where(x => !x.Key.Contains("_total", StringComparison.OrdinalIgnoreCase) && x.Key.Contains(','))
                .OrderBy(x => Part(x.Key, 0)).ThenBy(x => Part(x.Key, 1)).ToArray();
            // Uso total (mesma instância "_Total" do contador da barra) para o gráfico principal do painel.
            var total = all.FirstOrDefault(x => x.Key.Equals("_Total", StringComparison.OrdinalIgnoreCase));
            if (total.Key is not null)
            {
                _total.AddInstant(Math.Clamp(total.Value, 0, 100), Environment.TickCount64);
            }
            if (cores.Length == 0) return;
            foreach (var core in cores)
            {
                if (!_history.TryGetValue(core.Key, out var q)) _history[core.Key] = q = new Queue<double>(Capacity + 1);
                q.Enqueue(Math.Clamp(core.Value, 0, 100));
                while (q.Count > Capacity) q.Dequeue();
            }
            _order = cores.Select(c => c.Key).ToArray();
        }
    }

    /// <summary>Cópia do histórico, na ordem dos processadores lógicos (mais antigo primeiro).</summary>
    public IReadOnlyList<double[]> Snapshot()
    {
        lock (_gate) return _order.Select(k => _history[k].ToArray()).ToArray();
    }

    private static int Part(string key, int index)
    {
        var parts = key.Split(',');
        return index < parts.Length && int.TryParse(parts[index], out int n) ? n : int.MaxValue;
    }

    public void Dispose() { lock (_gate) _pdh?.Dispose(); }
}

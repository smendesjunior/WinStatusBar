namespace WinStatusBar.Core.Metrics;

/// <summary>Leitura atômica do histórico, incluindo a margem que ainda está saindo pela esquerda.</summary>
public readonly record struct ChartHistory(double[] Values, long Sequence, long UpdatedMs, int IntervalMs, int BatchSize,
    bool PerSecond = false)
{
    // Até 10 segundos entre coletas, mais duas amostras para a curva e a variação do intervalo.
    public const int Margin = 12;
    public const int Window = 60;
}

/// <summary>Histórico curto e thread-safe de uma métrica (padrão: 60 amostras), para os gráficos dos painéis.</summary>
public sealed class RingHistory(int capacity = ChartHistory.Window)
{
    private readonly Queue<double> _values = new(capacity + ChartHistory.Margin + 1);
    private readonly Lock _gate = new();
    private long _sequence, _updatedMs;
    private int _intervalMs, _batchSize;
    private long? _firstInstantMs;
    private long _lastSlot;
    public int Capacity { get; } = capacity;

    public void Add(double value) => Add(value, Environment.TickCount64);

    internal void Add(double value, long nowMs) => Append(double.IsFinite(value) ? value : 0, nowMs);

    internal void AddRate(double value, long nowMs) => Append(double.IsFinite(value) ? value : double.NaN, nowMs);

    /// <summary>Uma observação por segundo. NaN representa falta de amostra, nunca uma leitura zero.</summary>
    public void AddInstant(double? value, long nowMs)
    {
        lock (_gate)
        {
            long slot = (nowMs - (_firstInstantMs ?? nowMs)) / 1000;
            if (slot < _lastSlot || slot - _lastSlot >= Capacity)
            {
                Clear();
                slot = 0;
            }
            if (_firstInstantMs is not null && slot == _lastSlot) return;
            _firstInstantMs ??= nowMs;
            for (long i = _lastSlot + 1; i < slot; ++i) Append(double.NaN, nowMs);
            _lastSlot = slot;
            Append(value is double d && double.IsFinite(d) ? d : double.NaN, nowMs);
        }
    }

    private void Append(double value, long nowMs)
    {
        lock (_gate)
        {
            if (_sequence == 0 || nowMs != _updatedMs)
            {
                _intervalMs = _sequence == 0 ? 0 : (int)Math.Clamp(nowMs - _updatedMs, 0, int.MaxValue);
                _updatedMs = nowMs;
                _batchSize = 0;
            }
            ++_batchSize;
            ++_sequence;
            _values.Enqueue(value);
            while (_values.Count > Capacity + ChartHistory.Margin) _values.Dequeue();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _values.Clear();
            _firstInstantMs = null;
            _lastSlot = 0;
            _sequence = _updatedMs = _intervalMs = _batchSize = 0;
        }
    }

    /// <summary>Valores do mais antigo ao mais recente.</summary>
    public double[] Snapshot() { lock (_gate) return _values.TakeLast(Capacity).ToArray(); }

    public ChartHistory ChartSnapshot()
    {
        lock (_gate) return new(_values.ToArray(), _sequence, _updatedMs, _intervalMs, _batchSize, _firstInstantMs is not null);
    }
}

namespace WinStatusBar.Core.Metrics;

/// <summary>Taxas médias por segundo. Um ciclo pode cobrir uma fração de segundo ou vários segundos.</summary>
public sealed class RateHistory
{
    private readonly RingHistory _seconds = new(60);
    private long? _last;
    private int _elapsed;
    private double _weighted;

    // A coleta é feita por um único produtor. A interface lê apenas segundos completos.
    public void Add(double? value, long nowMs)
    {
        // Uma lacuna, mesmo em parte de um segundo, invalida a média daquele segundo.
        double rate = value is double measured && double.IsFinite(measured) ? measured : double.NaN;
        long? previous = _last;
        _last = nowMs;
        if (previous == nowMs) return;
        long delta = nowMs - (previous ?? nowMs);
        if (delta is <= 0 or >= 60000)
        {
            _seconds.Clear();
            _elapsed = 0;
            _weighted = 0;
            _seconds.AddRate(rate, nowMs);
            return;
        }
        while (delta > 0)
        {
            int duration = Math.Min(1000 - _elapsed, (int)delta);
            _weighted += rate * duration;
            _elapsed += duration;
            delta -= duration;
            if (_elapsed < 1000) break;
            _seconds.AddRate(_weighted / 1000, nowMs);
            _weighted = 0;
            _elapsed = 0;
        }
    }

    public double[] Snapshot() => _seconds.Snapshot();
    public ChartHistory ChartSnapshot() => _seconds.ChartSnapshot() with { PerSecond = true };
}

/// <summary>As taxas, as duas séries e a identificação de origem são lidas juntas.</summary>
public sealed class NetworkHistory
{
    private readonly Lock _gate = new();
    private RateHistory _up = new(), _down = new();
    private ulong[] _scope = [];
    private NetworkSample? _current;

    public void Add(NetworkSample sample, long nowMs)
    {
        var scope = sample.Measured.Select(n => n.Luid).Distinct().Order().ToArray();
        lock (_gate)
        {
            // Ausência de leitura não identifica um novo conjunto. A próxima coleta decide.
            if (scope.Length > 0 && !_scope.SequenceEqual(scope))
            {
                _scope = scope;
                _up = new();
                _down = new();
            }
            _up.Add(sample.UploadBytesPerSec, nowMs);
            _down.Add(sample.DownloadBytesPerSec, nowMs);
            _current = sample;
        }
    }

    public (NetworkSample? Sample, ChartHistory Download, ChartHistory Upload) Snapshot()
    {
        lock (_gate) return (_current, _down.ChartSnapshot(), _up.ChartSnapshot());
    }
}

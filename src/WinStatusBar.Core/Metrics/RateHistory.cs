namespace WinStatusBar.Core.Metrics;

/// <summary>Taxas médias por segundo. Um ciclo pode cobrir uma fração de segundo ou vários segundos.</summary>
public sealed class RateHistory
{
    private readonly RingHistory _seconds = new(60);
    private long? _last;
    private int _elapsed;
    private double _weighted;

    // A coleta é feita por um único produtor. A interface lê apenas segundos completos.
    public void Add(double rate, long nowMs)
    {
        if (!double.IsFinite(rate)) rate = 0;
        long? previous = _last;
        _last = nowMs;
        if (previous == nowMs) return;
        long delta = nowMs - (previous ?? nowMs);
        if (delta is <= 0 or >= 60000)
        {
            _seconds.Clear();
            _elapsed = 0;
            _weighted = 0;
            _seconds.Add(rate, nowMs);
            return;
        }
        while (delta > 0)
        {
            int duration = Math.Min(1000 - _elapsed, (int)delta);
            _weighted += rate * duration;
            _elapsed += duration;
            delta -= duration;
            if (_elapsed < 1000) break;
            _seconds.Add(_weighted / 1000, nowMs);
            _weighted = 0;
            _elapsed = 0;
        }
    }

    public double[] Snapshot() => _seconds.Snapshot();
    public ChartHistory ChartSnapshot() => _seconds.ChartSnapshot() with { PerSecond = true };
}

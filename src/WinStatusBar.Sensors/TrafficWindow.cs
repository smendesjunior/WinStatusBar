using WinStatusBar.Core.Ipc;

/// <summary>Janela de 3 s, em fatias de 50 ms. O espaço independe do número de pacotes e de leitores.</summary>
internal sealed class TrafficWindow
{
    private const int Interval = 50, Slices = 3000 / Interval, MaxProcesses = 2048;
    private readonly Dictionary<uint, Counters> _processes = [];
    private long _incompleteUntil, _nextPrune;

    private sealed class Counters
    {
        public long Last;
        public readonly (long Start, long Received, long Sent)[] Buckets = new (long, long, long)[Slices];
    }

    public void Record(long tick, uint pid, int bytes, bool received)
    {
        if (pid == 0 || bytes <= 0) return;
        lock (_processes)
        {
            if (!_processes.TryGetValue(pid, out var process))
            {
                if (tick >= _nextPrune)
                {
                    foreach (var pair in _processes)
                        if (pair.Value.Last <= tick - 3000) _processes.Remove(pair.Key);
                    _nextPrune = tick + 500;
                }
                if (_processes.Count >= MaxProcesses) { _incompleteUntil = tick + 3000; return; }
                _processes.Add(pid, process = new());
            }
            process.Last = tick;
            long slice = tick / Interval;
            ref var bucket = ref process.Buckets[slice % Slices];
            if (bucket.Start / Interval != slice || bucket.Received + bucket.Sent == 0) bucket = (tick, 0, 0);
            if (received) bucket.Received += bytes;
            else bucket.Sent += bytes;
        }
    }

    public NetUsageReading Read(long tick, DateTimeOffset now)
    {
        List<NetUsageEntry> entries = [];
        lock (_processes)
        {
            long first = (tick / Interval - Slices + 1) * Interval;
            foreach (var (pid, process) in _processes)
            {
                if (process.Last < first) continue;
                long received = 0, sent = 0, earliest = tick;
                foreach (var bucket in process.Buckets)
                {
                    if (bucket.Start < first || bucket.Received + bucket.Sent == 0) continue;
                    received += bucket.Received;
                    sent += bucket.Sent;
                    earliest = Math.Min(earliest, bucket.Start);
                }
                if (received + sent > 0)
                    entries.Add(new(pid, received / 3, sent / 3, now.AddMilliseconds(earliest - tick), received, sent));
            }
            return new(entries, now, tick < _incompleteUntil ? NetUsageState.Partial : NetUsageState.Measured);
        }
    }
}

namespace WinStatusBar.Core.Metrics;

/// <summary>Uma geração por configuração de hardware, compartilhada pelos painéis dos monitores.</summary>
public static class HardwareCache
{
    private static int _generation;
    public static int Generation => Volatile.Read(ref _generation);
    public static void Invalidate() => Interlocked.Increment(ref _generation);
}

/// <summary>Reutiliza a coleta em andamento e reduz a espera até nova tentativa quando a leitura falhar.</summary>
public sealed class HardwareCache<T>(TimeSpan lifetime, Func<T, bool>? valid = null)
{
    private readonly Lock _gate = new();
    private Task<T>? _task;
    private long _started;
    private int _generation;

    public Task<T> GetAsync(Func<Task<T>> read)
    {
        lock (_gate)
        {
            long now = Environment.TickCount64;
            int generation = HardwareCache.Generation;
            if (_task is not null && generation == _generation)
            {
                if (!_task.IsCompleted) return _task;
                bool success = _task.IsCompletedSuccessfully && (valid is null || valid(_task.Result));
                if (now - _started < (success ? lifetime.TotalMilliseconds : 30_000)) return _task;
            }
            _generation = generation;
            _started = now;
            return _task = read();
        }
    }
}

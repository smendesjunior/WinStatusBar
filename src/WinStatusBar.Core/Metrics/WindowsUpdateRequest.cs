namespace WinStatusBar.Core.Metrics;

/// <summary>A request is acknowledged by observed activity, never by a successful process exit.</summary>
public sealed class WindowsUpdateRequest
{
    private readonly object gate = new();
    private long generation;
    private DateTimeOffset? started;
    private DateTime? lastScan;
    private string? error;

    public bool TryStart(DateTimeOffset now, out long id)
    {
        lock (gate)
        {
            if (started is not null) { id = 0; return false; }
            id = ++generation;
            started = now;
            error = null;
            return true;
        }
    }

    public (bool Waiting, string? Error) Observe(DateTimeOffset now, DateTime? scan, bool active)
    {
        lock (gate)
        {
            if (active || scan is DateTime value && (lastScan is null || value > lastScan))
            {
                started = null;
                error = null;
            }
            if (scan is not null) lastScan = scan;
            if (started is DateTimeOffset time && now - time >= TimeSpan.FromSeconds(90))
            {
                started = null;
                error = "O Windows não confirmou o início. Verifique o estado antes de tentar novamente.";
            }
            return (started is not null, error);
        }
    }

    public void ObservedActivity()
    {
        lock (gate) { started = null; error = null; }
    }

    public void Complete(long id, string? failure)
    {
        lock (gate)
        {
            if (id != generation || started is null) return;
            started = null;
            error = failure;
        }
    }
}

/// <summary>Concurrent readers share the same work, even if one caller stops waiting.</summary>
public sealed class SnapshotReader<T>(Func<T> read)
{
    private readonly object gate = new();
    private Task<T>? pending;
    public Task<T> ReadAsync()
    {
        lock (gate)
        {
            if (pending is null || pending.IsCompleted) pending = Task.Run(read);
            return pending;
        }
    }
}

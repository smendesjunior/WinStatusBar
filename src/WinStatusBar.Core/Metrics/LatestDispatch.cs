namespace WinStatusBar.Core.Metrics;

/// <summary>Uma única entrega pendente por fluxo. Quem coleta guarda o histórico antes de publicar.</summary>
public sealed class LatestDispatch(Func<Action, bool> enqueue, CancellationToken stop)
{
    private readonly Lock _gate = new();
    private Action? _latest;
    private bool _queued;
    private int _version;

    public int Version => Volatile.Read(ref _version);

    public void Invalidate()
    {
        lock (_gate)
        {
            Interlocked.Increment(ref _version);
            _latest = null;
        }
    }

    public void Post(int version, Action render)
    {
        lock (_gate)
        {
            if (stop.IsCancellationRequested || version != _version) return;
            _latest = render;
            if (_queued) return;
            _queued = true;
            try { if (enqueue(Deliver)) return; }
            catch { _queued = false; _latest = null; throw; }
            _queued = false;
            _latest = null;
        }
    }

    private void Deliver()
    {
        Action? next;
        int version;
        lock (_gate)
        {
            _queued = false;
            next = _latest;
            _latest = null;
            version = _version;
        }
        if (!stop.IsCancellationRequested && version == Version) next?.Invoke();
    }
}

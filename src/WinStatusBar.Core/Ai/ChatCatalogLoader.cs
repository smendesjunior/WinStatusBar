namespace WinStatusBar.Core.Ai;

/// <summary>Uma leitura pendente por destino. A troca de conta invalida a leitura inteira.
/// O prazo de um consumidor só interrompe o provedor quando não há outros aguardando a lista.</summary>
public sealed class ChatCatalogLoader
{
    private sealed class Probe(object identity, CancellationTokenSource stop, Task<AgentPrompt.Catalog> task)
    {
        public readonly object Identity = identity;
        public readonly CancellationTokenSource Stop = stop;
        public readonly Task<AgentPrompt.Catalog> Task = task;
        public int Waiters;
    }

    private readonly Lock _lock = new();
    private Probe? _active;

    public void Cancel()
    {
        lock (_lock)
        {
            var pending = _active;
            _active = null;
            pending?.Stop.Cancel();
        }
    }

    public async Task<AgentPrompt.Catalog> GetAsync(object identity, Func<CancellationToken, Task<AgentPrompt.Catalog>> read, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Probe probe;
        lock (_lock)
        {
            if (_active != null && !Equals(identity, _active.Identity)) Cancel();
            if (_active == null)
            {
                var stop = new CancellationTokenSource();
                try { _active = new(identity, stop, read(stop.Token).WaitAsync(stop.Token)); }
                catch { stop.Dispose(); throw; }
            }
            probe = _active;
            probe.Waiters++;
        }
        try
        {
            var catalog = await probe.Task.WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            probe.Stop.Token.ThrowIfCancellationRequested();
            return catalog;
        }
        finally
        {
            lock (_lock)
            {
                if (--probe.Waiters == 0)
                {
                    if (_active == probe) _active = null;
                    if (!probe.Task.IsCompleted) probe.Stop.Cancel();
                    probe.Stop.Dispose();
                }
            }
        }
    }
}

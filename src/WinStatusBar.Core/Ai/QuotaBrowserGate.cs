namespace WinStatusBar.Core.Ai;

/// <summary>A página de cotas tem um único dono. Entrar e sair cancelam e aguardam a leitura anterior.</summary>
public sealed class QuotaBrowserGate
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private CancellationTokenSource? _reading;
    private int _waiting;
    public bool ExclusivePending => Volatile.Read(ref _waiting) != 0;

    public void CancelRefresh()
    {
        lock (_sync) _reading?.Cancel();
    }

    public async Task RefreshAsync(Func<CancellationToken, Task> run)
    {
        using var request = new CancellationTokenSource();
        lock (_sync)
        {
            if (ExclusivePending || !_gate.Wait(0)) return;
            _reading = request;
        }
        try { await run(request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            lock (_sync) _reading = null;
            _gate.Release();
        }
    }

    public async Task ExclusiveAsync(Func<Task> run)
    {
        Interlocked.Increment(ref _waiting);
        try
        {
            CancelRefresh();
            await _gate.WaitAsync();
            try { await run(); }
            finally { _gate.Release(); }
        }
        finally { Interlocked.Decrement(ref _waiting); }
    }
}

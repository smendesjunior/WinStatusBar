namespace WinStatusBar.Core.Metrics;

/// <summary>Registra o trabalho antes de agendá-lo. Mesmo se a espera de saída acabar, os sensores
/// só são liberados pelo último trabalho, depois de sair das chamadas nativas.</summary>
public sealed class MonitoringWorkers
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _active;
    private bool _closing;

    public MonitoringWorkers() => Token = _stop.Token;
    public CancellationToken Token { get; }

    public Task Run(Func<CancellationToken, Task> work) =>
        Track(ct => Task.Run(() => work(ct), ct));

    public async Task Track(Func<CancellationToken, Task> work)
    {
        lock (_gate)
        {
            if (_closing) return;
            _active++;
        }
        try
        {
            if (!Token.IsCancellationRequested) await work(Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
        finally
        {
            lock (_gate)
                if (--_active == 0 && _closing) _drained.TrySetResult();
        }
    }

    public Task Stop(Action release, TimeSpan timeout)
    {
        lock (_gate)
        {
            if (_closing) return _released.Task;
            _closing = true;
            if (_active == 0) _drained.TrySetResult();
        }
        try { _stop.Cancel(); }
        finally
        {
            _drained.Task.Wait(timeout);
            _ = ReleaseAsync(release);
        }
        return _released.Task;
    }

    private async Task ReleaseAsync(Action release)
    {
        await _drained.Task.ConfigureAwait(false);
        try
        {
            release();
            _released.TrySetResult();
        }
        catch (Exception e) { _released.TrySetException(e); }
        finally { _stop.Dispose(); }
    }
}

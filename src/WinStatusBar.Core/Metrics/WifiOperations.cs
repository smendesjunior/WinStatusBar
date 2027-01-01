namespace WinStatusBar.Core.Metrics;

public enum WifiStage { Connecting, Verifying, Connected, Failed, Unknown }

public sealed record WifiAttempt(Guid Adapter, long Id, string Network, WifiStage Stage, string? Detail = null)
{
    public bool Pending => Stage is WifiStage.Connecting or WifiStage.Verifying;
    internal long UpdatedMs { get; init; } = Environment.TickCount64;
}

/// <summary>O Windows mantém a solicitação após fechar a janela. Cada painel observa a mesma tentativa.</summary>
public sealed class WifiOperations
{
    private readonly Dictionary<Guid, WifiAttempt> _current = [];
    private readonly Lock _gate = new();
    private long _sequence;
    public event Action<WifiAttempt>? Changed;

    public WifiAttempt? Current(Guid adapter)
    {
        lock (_gate) return _current.GetValueOrDefault(adapter);
    }

    public IReadOnlyList<WifiAttempt> Pending()
    {
        lock (_gate) return _current.Values.Where(a => a.Pending).ToList();
    }

    public WifiAttempt? RecentResult()
    {
        lock (_gate) return _current.Values.Where(a => !a.Pending && Environment.TickCount64 - a.UpdatedMs < 60_000)
            .MaxBy(a => a.UpdatedMs);
    }

    public bool TryConnect(WifiNetwork network, string password)
    {
        var attempt = Begin(network.Adapter, network.Name);
        if (attempt is null) return false;
        _ = Task.Run(async () =>
        {
            try
            {
                await WifiNetworks.ConnectAsync(network, password, CancellationToken.None,
                    () => Update(attempt, WifiStage.Verifying)).ConfigureAwait(false);
                Update(attempt, WifiStage.Connected);
            }
            catch (TimeoutException) { Update(attempt, WifiStage.Unknown); }
            catch (Exception ex) { Update(attempt, WifiStage.Failed, ex.Message); }
        });
        return true;
    }

    internal WifiAttempt? Begin(Guid adapter, string name)
    {
        WifiAttempt attempt;
        lock (_gate)
        {
            if (_current.GetValueOrDefault(adapter)?.Pending == true) return null;
            _current[adapter] = attempt = new(adapter, ++_sequence, name, WifiStage.Connecting);
        }
        Changed?.Invoke(attempt);
        return attempt;
    }

    internal void Update(WifiAttempt attempt, WifiStage stage, string? detail = null)
    {
        lock (_gate)
        {
            if (!_current.TryGetValue(attempt.Adapter, out var active) || active.Id != attempt.Id || !active.Pending) return;
            _current[attempt.Adapter] = attempt = active with { Stage = stage, Detail = detail, UpdatedMs = Environment.TickCount64 };
        }
        Changed?.Invoke(attempt);
    }
}

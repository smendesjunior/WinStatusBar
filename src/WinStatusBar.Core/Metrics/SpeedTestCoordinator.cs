namespace WinStatusBar.Core.Metrics;

/// <summary>Uma medição por aplicativo. A reserva manual antecede o cancelamento da automática.</summary>
public sealed class SpeedTestCoordinator
{
    private readonly Lock _gate = new();
    private Reservation? _manual, _automatic;

    public void CancelAll()
    {
        Reservation? manual, automatic;
        lock (_gate) { manual = _manual; automatic = _automatic; }
        manual?.Cancel();
        automatic?.Cancel();
    }

    public Reservation? Reserve(bool manual)
    {
        Reservation? previous;
        Reservation reservation;
        lock (_gate)
        {
            if (_manual is not null || (!manual && _automatic is not null)) return null;
            previous = _automatic;
            reservation = new(this, previous?.Completed ?? Task.CompletedTask);
            if (manual) _manual = reservation;
            else _automatic = reservation;
        }
        previous?.Cancel();
        return reservation;
    }

    public sealed class Reservation : IDisposable
    {
        private readonly SpeedTestCoordinator _owner;
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _cts = new();
        internal Task Completed => _done.Task;
        public Task Ready { get; }
        public CancellationToken Token { get; }
        internal Reservation(SpeedTestCoordinator owner, Task ready)
        {
            _owner = owner;
            Ready = ready;
            Token = _cts.Token;
        }
        internal void Cancel()
        {
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        public void Dispose()
        {
            lock (_owner._gate)
            {
                if (_owner._manual == this) _owner._manual = null;
                else if (_owner._automatic == this) _owner._automatic = null;
                else return;
            }
            _done.TrySetResult();
            _cts.Dispose();
        }
    }
}

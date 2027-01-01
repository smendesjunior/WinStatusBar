namespace CodexIAs;

/// <summary>Thread da interface (WebView2 só funciona nela). Os pedidos chegam de outras threads e são enfileirados aqui.</summary>
internal static class Ui
{
    private static SynchronizationContext? _context;
    private static int _threadId;

    /// <summary>Chamado uma vez na thread da interface, depois de criar o primeiro controle do WinForms.</summary>
    public static void Init()
    {
        _context = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _threadId = Environment.CurrentManagedThreadId;
    }

    public static Task<T> Run<T>(Func<Task<T>> work) => Run(_ => work(), default);

    public static async Task<T> Run<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(9));
        var token = deadline.Token;
        token.ThrowIfCancellationRequested();
        if (_context is null) throw new InvalidOperationException("Interface indisponível.");
        if (Environment.CurrentManagedThreadId == _threadId) return await work(token).WaitAsync(token);
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        int pending = 1;
        using var timer = new System.Threading.Timer(_ =>
        {
            if (Interlocked.Exchange(ref pending, 0) == 1) done.TrySetException(new TimeoutException("A interface não respondeu."));
        }, null, TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);
        _context.Post(async _ =>
        {
            if (Interlocked.Exchange(ref pending, 0) == 0 || token.IsCancellationRequested) return;
            try { done.TrySetResult(await work(token)); }
            catch (Exception ex) { done.TrySetException(ex); }
        }, null);
        return await done.Task.WaitAsync(token).ConfigureAwait(false);
    }
}

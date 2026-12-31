using System.Net.Sockets;

namespace WinStatusBar.Core.Ai.Codex;

/// <summary>Cancela o trabalho quando o cliente fecha a conexão, mesmo sem streaming para denunciar a saída.</summary>
public static class LocalRequest
{
    public static async Task<T> RunAsync<T>(Socket socket, CancellationToken stop, Func<CancellationToken, Task<T>> work)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stop);
        async Task WatchAsync()
        {
            try
            {
                while (!cancel.IsCancellationRequested)
                {
                    if (socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0) break;
                    await Task.Delay(500, cancel.Token);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
            cancel.Cancel();
        }
        var watcher = WatchAsync();
        try
        {
            cancel.Token.ThrowIfCancellationRequested();
            return await work(cancel.Token);
        }
        finally { cancel.Cancel(); await watcher; }
    }
}

using System.Collections.Concurrent;
using System.Diagnostics;

namespace WinStatusBar.Core.Ai;

/// <summary>Canal de uma CLI iniciada por este pedido. Não gerencia sessões independentes.</summary>
public static class CliExchange
{
    public static string Pending => LocalizedText.T("O agente ainda não confirmou o encerramento. Aguarde antes de iniciar outro pedido.");
    private static readonly ConcurrentDictionary<Process, byte> Unfinished = new();
    public static bool HasPending => !Unfinished.IsEmpty;

    // Não esperar a escrita inteira antes de escoar a saída: ambos os pipes têm capacidade finita.
    public static async Task PumpAsync(Func<Task> send, TextReader output, Action<string> receive, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sending = Task.Run(send, ct);
        try
        {
            while (true)
            {
                var reading = output.ReadLineAsync(ct).AsTask();
                if (!sending.IsCompletedSuccessfully && await Task.WhenAny(reading, sending) == sending)
                    await sending;
                if (await reading is not { } line) break;
                ct.ThrowIfCancellationRequested();
                receive(line);
            }
            await sending.WaitAsync(ct);
        }
        finally
        {
            if (!sending.IsCompletedSuccessfully)
                _ = sending.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    public static async Task<bool> FinishAsync(Process? process)
    {
        if (process is null) return true;
        Unfinished.TryAdd(process, 0);
        try
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
            }
            if (!process.HasExited) return false;
            Unfinished.TryRemove(process, out _);
            return true;
        }
        catch { return false; }
        finally
        {
            if (Unfinished.ContainsKey(process)) _ = ObserveExitAsync(process);
            else process.Dispose();
        }
    }

    private static async Task ObserveExitAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync();
            if (process.HasExited)
            {
                Unfinished.TryRemove(process, out _);
                process.Dispose();
            }
        }
        catch { /* Sem confirmação de término, não admitimos outro pedido. */ }
    }
}

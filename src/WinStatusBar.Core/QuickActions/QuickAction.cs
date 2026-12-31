namespace WinStatusBar.Core.QuickActions;

/// <summary>Instantâneo da janela anterior ao painel. App é o nome do processo em minúsculas, sem extensão.</summary>
public sealed record QuickTarget(nint Window, uint Pid, string App, string Title, string[] Files,
    string Text = "", string Selection = "", string Identity = "");

public sealed record ActionRun(QuickTarget Target, string Input,
    Func<string, CancellationToken, Task<string>> AskAsync, CancellationToken Token);

// Uma interrupção depois da primeira escrita precisa preservar o recibo para o usuário.
public sealed class PartialActionException(string message, Exception cause) : InvalidOperationException(message, cause);

/// <summary>Run executa fora da thread da interface. Agent é um pedido para o executor do chat,
/// usado somente quando a tarefa precisa das ferramentas de um agente.</summary>
public sealed record QuickAction(string Id, string Name, string Group,
    Func<ActionRun, Task<string>>? Run = null, string? Agent = null, string? Hint = null,
    bool Writes = true, bool UsesAI = false, string? Disabled = null, bool Required = false);

public static class ActionSta
{
    public static Task<T> Run<T>(Func<T> task, CancellationToken token)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { token.ThrowIfCancellationRequested(); completion.TrySetResult(task()); }
            catch (OperationCanceledException) { completion.TrySetCanceled(token); }
            catch (Exception e) { completion.TrySetException(e); }
        }) { IsBackground = true, Name = "WinStatusBar.QuickActions.STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}

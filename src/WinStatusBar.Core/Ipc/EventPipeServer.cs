using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Buffers;
using System.Text.Json;

namespace WinStatusBar.Core.Ipc;

/// <summary>Servidor de Named Pipe local. ACL: somente o usuário atual. Uma mensagem JSON por conexão.</summary>
public sealed class EventPipeServer : IDisposable
{
    private CancellationTokenSource? _cts;
    public event Action<EventMessage>? MessageReceived;
    public event Action<Exception>? Error;
    private readonly Lock _gate = new();
    private long _received, _accepted, _rejected;
    public long Received => Interlocked.Read(ref _received);
    public long Accepted => Interlocked.Read(ref _accepted);
    public long Rejected => Interlocked.Read(ref _rejected);
    public string? LastError { get; private set; }
    public string? PreviousError { get; private set; }
    public DateTimeOffset? LastSuccessAt { get; private set; }

    public void Start()
    {
        lock (_gate)
        {
            Stop();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            for (int i = 0; i < 2; i++) _ = Task.Run(() => LoopAsync(token));
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }
    }

    private static NamedPipeServerStream Create()
    {
        var security = new PipeSecurity();
        var user = WindowsIdentity.GetCurrent().User!;
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        // A ACL explícita (somente o usuário atual) substitui PipeOptions.CurrentUserOnly, que não pode ser combinada com PipeSecurity.
        return NamedPipeServerStreamAcl.Create(PipeNames.Events, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 0, security);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = Create();
                await server.WaitForConnectionAsync(ct);
                await ReceiveAsync(server, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (ct.IsCancellationRequested) return;
                    if (LastError != ex.Message) Error?.Invoke(ex);
                    LastError = PreviousError = ex.Message;
                }
                try { await Task.Delay(500, ct); } catch { return; }
            }
        }
    }

    internal async Task ReceiveAsync(Stream stream, CancellationToken ct)
    {
        const int limit = 64 * 1024;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        byte[] buffer = ArrayPool<byte>.Shared.Rent(limit + 1);
        EventMessage? message = null;
        string reason = "Mensagem do Claude inválida ou incompatível.";
        try
        {
            int length = 0;
            while (length <= limit)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(length, limit + 1 - length), deadline.Token);
                if (n == 0) break;
                length += n;
            }
            if (length > limit) reason = "Mensagem do Claude acima de 64 KiB.";
            else message = JsonSerializer.Deserialize(buffer.AsSpan(0, length), EventMessageContext.Default.EventMessage);
        }
        catch (JsonException) { }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { reason = "Tempo esgotado ao receber mensagem do Claude."; }
        catch (IOException) { reason = "Conexão com o coletor interrompida."; }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }

        // Start/Stop usam a mesma trava. Uma leitura de uma geração cancelada não publica na próxima.
        lock (_gate)
        {
            if (ct.IsCancellationRequested) return;
            Interlocked.Increment(ref _received);
            if (message is null || !message.IsValid(DateTimeOffset.UtcNow))
            {
                Interlocked.Increment(ref _rejected);
                LastError = PreviousError = reason;
                return;
            }
            Interlocked.Increment(ref _accepted);
            LastError = null;
            LastSuccessAt = DateTimeOffset.Now;
            MessageReceived?.Invoke(message);
        }
    }

    public void Dispose() => Stop();
}

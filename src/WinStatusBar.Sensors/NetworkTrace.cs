using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;
using WinStatusBar.Core.Ipc;

/// <summary>
/// Bytes enviados e recebidos por processo, lidos dos eventos "Microsoft-Windows-Kernel-Network" do Windows (TCP e
/// UDP, IPv4 e IPv6) — a mesma fonte do Gerenciador de Tarefas. Só tamanhos e números de processo; nenhum conteúdo,
/// endereço ou porta é guardado. A taxa é a média dos últimos 3 s.
/// </summary>
internal sealed class NetworkTrace : IDisposable
{
    private const string SessionName = "WinStatusBar-Rede";
    private readonly TrafficWindow _traffic = new();
    private volatile bool _running;
    private TraceEventSession? _session;

    public void Start()
    {
        _session = new TraceEventSession(SessionName) { StopOnDispose = true };
        _session.Source.Dynamic.All += OnEvent;
        _session.EnableProvider("Microsoft-Windows-Kernel-Network");
        var thread = new Thread(() =>
        {
            _running = true;
            try { _session.Source.Process(); }
            catch { /* A barra recebe Stopped em vez de uma leitura vazia. */ }
            finally { _running = false; }
        }) { IsBackground = true, Name = "NetworkTrace" };
        thread.Start();
    }

    private void OnEvent(TraceEvent e)
    {
        string name = e.EventName ?? "";
        bool recv = name.Contains("recv", StringComparison.OrdinalIgnoreCase) || name.Contains("received", StringComparison.OrdinalIgnoreCase);
        bool send = name.Contains("sent", StringComparison.OrdinalIgnoreCase) || name.Contains("send", StringComparison.OrdinalIgnoreCase);
        if (!recv && !send) return;
        int pidIndex = e.PayloadIndex("PID"), sizeIndex = e.PayloadIndex("size");
        if (pidIndex < 0 || sizeIndex < 0) return;
        try
        {
            uint pid = Convert.ToUInt32(e.PayloadValue(pidIndex));
            int size = Convert.ToInt32(e.PayloadValue(sizeIndex));
            if (pid == 0 || size <= 0) return;
            _traffic.Record(Environment.TickCount64, pid, size, recv);
        }
        catch { }
    }

    public NetUsageReading Read() => _running
        ? _traffic.Read(Environment.TickCount64, DateTimeOffset.UtcNow)
        : new([], DateTimeOffset.UtcNow, NetUsageState.Stopped);

    public void Dispose() { try { _session?.Dispose(); } catch { } }
}

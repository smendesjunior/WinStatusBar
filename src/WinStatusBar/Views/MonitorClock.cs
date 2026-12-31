using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using WinStatusBar.Interop;

namespace WinStatusBar.Views;

/// <summary>
/// Uma espera por saída ativa, compartilhada pela barra, pelo chat e pelos painéis naquele monitor.
/// O sinal vem da própria saída, mesmo se o monitor principal usar outra frequência.
/// </summary>
internal sealed class MonitorClock
{
    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();
    private readonly DispatcherQueueHandler _draw;
    private readonly FrameCadence _cadence, _chartCadence;
    private DispatcherQueueTimer? _timer, _watch;
    private VerticalBlankLease? _lease;
    private bool _rendering;
    private readonly MonitorPulses _pulses;
    private volatile bool _stopped;

    public event Action<double>? Frame;
    public event Action<double>? ChartFrame;
    public bool Empty => Frame is null && ChartFrame is null;

    public MonitorClock(string device)
    {
        int hz = device.Length == 0 ? 0 : DisplayTiming.RefreshRate(device);
        _cadence = new FrameCadence(hz);
        _chartCadence = FrameCadence.ForCharts(hz, Environment.ProcessorCount, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        _pulses = new MonitorPulses(_cadence, _chartCadence);
        _draw = Draw;
        if (!_cadence.UseVerticalBlank) { StartTimer(); return; }
        var lease = _lease = VerticalBlankLease.TryAcquire(device, Environment.TickCount64, OnPulse);
        if (lease is null) { Fallback(); return; }
        // O driver pode não devolver nem erro nem pulso. A vigia roda no dispatcher, sem bloquear a UI.
        _watch = _queue.CreateTimer();
        _watch.Interval = TimeSpan.FromMilliseconds(250);
        _watch.IsRepeating = true;
        _watch.Tick += CheckSignal;
        _watch.Start();
        try { new Thread(() => Listen(device, hz, lease)) { IsBackground = true, Name = "WinStatusBar VBlank" }.Start(); }
        catch (Exception ex) { lease.Release(); App.Log("Sincronismo do monitor: " + ex.Message); Fallback(); }
    }

    private static void Listen(string device, int hz, VerticalBlankLease lease)
    {
        try { DisplayTiming.Listen(device, hz, () => lease.Stopped, lease.Pulse); }
        catch (Exception ex) { App.Log("Sincronismo do monitor indisponível: " + ex.Message); }
        finally { lease.Release(); }
    }

    private void CheckSignal(DispatcherQueueTimer sender, object args)
    {
        if (_lease?.Expired(Environment.TickCount64) == true) Fallback();
    }

    private void StopWaiting()
    {
        _lease?.Stop();
        _lease = null;
        if (_watch is null) return;
        _watch.Stop();
        _watch.Tick -= CheckSignal;
        _watch = null;
    }

    private void OnPulse()
    {
        if (_stopped || !_pulses.ShouldEnqueue(Frame is not null, ChartFrame is not null)) return;
        if (!_queue.TryEnqueue(_draw)) _stopped = true;
    }

    private void Draw()
    {
        if (_rendering) return; // pulso enfileirado antes da perda do sinal
        var (effects, charts) = _pulses.Take();
        Dispatch(FrameClock.Now, effects, charts);
    }

    private void Dispatch(double now, bool effects, bool charts)
    {
        if (_stopped) return;
        if (effects) FrameCadence.Dispatch(Frame, now);
        if (charts) FrameCadence.Dispatch(ChartFrame, now);
    }

    private void Fallback()
    {
        StopWaiting();
        if (_stopped || _rendering) return;
        _rendering = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, object args)
    {
        double now = FrameClock.Now;
        Dispatch(now, _cadence.TakeRendering(now), _chartCadence.TakeRendering(now));
    }

    private void StartTimer()
    {
        _timer = _queue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(31);
        _timer.IsRepeating = true;
        _timer.Tick += OnTimer;
        _timer.Start();
    }

    private void OnTimer(DispatcherQueueTimer sender, object args)
    {
        double now = FrameClock.Now;
        Dispatch(now, true, _chartCadence.TakeRendering(now));
    }

    public void Stop()
    {
        // Sem Join na thread de UI. A espera libera o adaptador em seu próprio finally.
        _stopped = true;
        StopWaiting();
        if (_rendering) CompositionTarget.Rendering -= OnRendering;
        if (_timer is not null) { _timer.Stop(); _timer.Tick -= OnTimer; }
        Frame = ChartFrame = null;
    }
}

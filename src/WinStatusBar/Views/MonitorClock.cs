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
    private DispatcherQueueTimer? _timer;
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
        if (_cadence.UseVerticalBlank)
        {
            new Thread(() => Listen(device, hz)) { IsBackground = true, Name = "WinStatusBar VBlank" }.Start();
        }
        else StartTimer();
    }

    private void Listen(string device, int hz)
    {
        try { DisplayTiming.Listen(device, hz, () => _stopped, OnPulse); }
        catch (Exception ex) { App.Log("Sincronismo do monitor indisponível: " + ex.Message); }
        if (!_stopped) _queue.TryEnqueue(Fallback);
    }

    private void OnPulse()
    {
        if (_stopped || !_pulses.ShouldEnqueue(Frame is not null, ChartFrame is not null)) return;
        if (!_queue.TryEnqueue(_draw)) _stopped = true;
    }

    private void Draw()
    {
        var (effects, charts) = _pulses.Take();
        Dispatch(FrameClock.Now, effects, charts);
    }

    private void Dispatch(double now, bool effects, bool charts)
    {
        if (_stopped) return;
        if (effects) Frame?.Invoke(now);
        if (charts) ChartFrame?.Invoke(now);
    }

    private void Fallback()
    {
        if (_stopped) return;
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
        if (_rendering) CompositionTarget.Rendering -= OnRendering;
        if (_timer is not null) { _timer.Stop(); _timer.Tick -= OnTimer; }
        Frame = ChartFrame = null;
    }
}

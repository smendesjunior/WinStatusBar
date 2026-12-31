namespace WinStatusBar.Views;

/// <summary>Estado privativo de uma saída de vídeo, inclusive quando há várias barras na mesma thread.</summary>
internal sealed class FrameCadence(int hz)
{
    // EnumDisplaySettings informa 59 ou 60 para os modos de 59,94 Hz. Abaixo disso, ou sem
    // informação do driver (0/1), mantém-se o temporizador leve da versão anterior.
    public bool UseVerticalBlank => hz >= 59;
    public int TargetFps { get; private init; } = hz > 60 ? hz : 30;
    private int _phase;
    private double _next;

    public static FrameCadence ForCharts(int hz, int processors, long memoryBytes)
    {
        const long eightGiB = 8L << 30;
        bool modest = processors <= 4 || memoryBytes is > 0 and <= eightGiB;
        return new FrameCadence(hz) { TargetFps = hz >= 59 && !modest ? hz : 30 };
    }

    private static long _nextFailureLog;

    // A lista imutável permite que um efeito se remova durante o próprio quadro.
    public static void Dispatch(Action<double>? draw, double time)
    {
        foreach (var effect in Delegate.EnumerateInvocationList(draw))
        {
            try { effect(time); }
            catch (Exception ex)
            {
                long now = Environment.TickCount64;
                if (now < _nextFailureLog) continue;
                _nextFailureLog = now + 10_000;
                App.Log("Animação: " + ex.Message);
            }
        }
    }

    public bool TakePulse()
    {
        if (TargetFps == hz) return true;
        // Distribui 30 quadros pelos sinais da tela, mesmo sem divisor inteiro
        // (5 e 6 pulsos alternados a 165 Hz). Em 59,94 Hz, sempre um pulso a cada dois.
        _phase -= TargetFps;
        if (_phase >= 0) return false;
        _phase += Math.Max(60, hz);
        return true;
    }

    // Reserva para um driver sem VBlank. O Rendering do WinUI pode vir da tela mais rápida.
    // Não acumula quadros atrasados nem reinicia a fase de uma animação.
    public bool TakeRendering(double now)
    {
        double period = 1d / TargetFps;
        double tolerant = now + period * .2;
        if (tolerant < _next) return false;
        _next = tolerant >= _next + period ? now + period : _next + period;
        return true;
    }
}

/// <summary>Os dois grupos compartilham um único despacho pendente por monitor.</summary>
internal sealed class MonitorPulses(FrameCadence effects, FrameCadence charts)
{
    private const int Effects = 1, Charts = 2;
    private int _pending;

    public bool ShouldEnqueue(bool hasEffects, bool hasCharts)
    {
        // Manter a fase mesmo sem assinantes alinha os dois grupos a 30 fps em 60 Hz.
        bool effectPulse = effects.TakePulse();
        bool chartPulse = charts.TakePulse();
        int due = (effectPulse && hasEffects ? Effects : 0) | (chartPulse && hasCharts ? Charts : 0);
        // Um sinal posterior pode incluir o outro grupo no mesmo quadro, sem criar fila.
        return due != 0 && Interlocked.Or(ref _pending, due) == 0;
    }

    public (bool Effects, bool Charts) Take()
    {
        int due = Interlocked.Exchange(ref _pending, 0);
        return ((due & Effects) != 0, (due & Charts) != 0);
    }
}

/// <summary>
/// Uma espera nativa por saída, inclusive se o driver parar de responder. Parar solta a referência
/// à janela de imediato. Só a thread nativa, após devolver o adaptador, libera outra espera.
/// </summary>
internal sealed class VerticalBlankLease
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, VerticalBlankLease> Waiting =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly string _device;
    private Action? _pulse;
    private long _lastPulse;

    private VerticalBlankLease(string device, long now, Action pulse) => (_device, _lastPulse, _pulse) = (device, now, pulse);
    public static VerticalBlankLease? TryAcquire(string device, long now, Action pulse)
    {
        var lease = new VerticalBlankLease(device, now, pulse);
        return Waiting.TryAdd(device, lease) ? lease : null;
    }

    public bool Stopped => Volatile.Read(ref _pulse) is null;
    public bool Expired(long now) => Stopped || now - Volatile.Read(ref _lastPulse) >= 500;
    public void Pulse()
    {
        Volatile.Write(ref _lastPulse, Environment.TickCount64);
        Volatile.Read(ref _pulse)?.Invoke();
    }

    public void Stop() => Interlocked.Exchange(ref _pulse, null);
    public void Release()
    {
        Stop();
        Waiting.TryRemove(new KeyValuePair<string, VerticalBlankLease>(_device, this));
    }
}

namespace WinStatusBar.Views;

/// <summary>Estado privativo de uma saída de vídeo, inclusive quando há várias barras na mesma thread.</summary>
internal sealed class FrameCadence(int hz)
{
    // EnumDisplaySettings informa 59 ou 60 para os modos de 59,94 Hz. Abaixo disso, ou sem
    // informação do driver (0/1), mantém-se o temporizador leve da versão anterior.
    public bool UseVerticalBlank => hz >= 59;
    public int TargetFps => hz > 60 ? hz : 30;
    private bool _odd;
    private double _next;

    public bool TakePulse() => hz > 60 || (_odd = !_odd);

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

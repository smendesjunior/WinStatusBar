namespace WinStatusBar.Core.Clip;

/// <summary>Durante a animação, HorizontalOffset ainda pode apontar para um cartão anterior.</summary>
public sealed class ClipWheel
{
    double target;
    int direction;
    long lastMove;

    public void Reset() => direction = 0;

    public double Advance(double offset, double limit, double step, int delta, long now)
    {
        int next = Math.Sign(delta);
        // Somar cada passo ao destino pendente. Ao inverter a roda, partir da posição visível.
        if (next == direction && now - lastMove < 250)
            offset = next < 0 ? Math.Max(offset, target) : Math.Min(offset, target);
        lastMove = now;
        direction = next;
        return target = ClipBarLayout.Scroll(offset, limit, step, delta);
    }
}

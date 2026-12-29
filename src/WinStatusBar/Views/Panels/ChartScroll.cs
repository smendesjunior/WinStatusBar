using WinStatusBar.Core.Metrics;

namespace WinStatusBar.Views.Panels;

/// <summary>
/// Distância, em amostras, entre a borda direita visível e o ponto mais recente.
/// A posição depende do tempo, não do número de quadros ou de notificações do painel.
/// </summary>
internal sealed class ChartScroll
{
    private long _sequence, _updatedMs;
    private double _start, _duration, _distance;

    public double Remaining(double now) => _duration <= 0 ? 0 :
        _distance * Math.Clamp(1 - (now - _start) / _duration, 0, 1);

    public void Update(ChartHistory history, double now, long nowMs)
    {
        if (_sequence == history.Sequence && _updatedMs == history.UpdatedMs) return;
        long added = history.Sequence - _sequence;
        bool continuous = _sequence > 0 && added is > 0 and <= ChartHistory.Margin &&
            history.UpdatedMs > _updatedMs && history.UpdatedMs - _updatedMs < 20_000;
        // Uma coleta antecipada não pode levar os pontos antigos para trás.
        // Na abertura, entre na fase atual sem reproduzir o período em que o painel ficou fechado.
        double interval = history.IntervalMs is > 0 and < 20_000 ? history.IntervalMs / 1000d : 0;
        double distance = continuous ? added + Remaining(now) : history.BatchSize;
        // CPU e rede avançam um ponto por segundo, inclusive quando o intervalo de coleta
        // é de 1,5 s e o histórico alterna entre lotes de um e dois pontos.
        if (history.PerSecond && !continuous) distance = Math.Max(distance, interval);
        _distance = Math.Clamp(distance, 0, Math.Min(ChartHistory.Margin, Math.Max(0, history.Values.Length - 1)));
        _duration = history.PerSecond && interval > 0 ? _distance : interval;
        _start = continuous ? now : now - Math.Max(0, nowMs - history.UpdatedMs) / 1000d;
        _sequence = history.Sequence;
        _updatedMs = history.UpdatedMs;
    }

    // Folga para não desmontar e remontar o relógio a cada atraso de poucos milissegundos.
    public bool Expired(double now) => _distance == 0 || _duration == 0 || now > _start + _duration + .25;

    // Comprimento aproximado da Bézier com x linear e y = 3t² - 2t³.
    // Só os trechos descartados do tracejado precisam desta conta.
    public static double SegmentLength(double width, double height)
    {
        if (height == 0) return width;
        const int parts = 8;
        double dx = width / parts, y = 0, length = 0;
        for (int i = 1; i <= parts; ++i)
        {
            double t = (double)i / parts;
            double next = height * t * t * (3 - 2 * t);
            length += Math.Sqrt(dx * dx + (next - y) * (next - y));
            y = next;
        }
        return length;
    }

    public void Reset()
    {
        _sequence = _updatedMs = 0;
        _duration = _distance = 0;
    }
}

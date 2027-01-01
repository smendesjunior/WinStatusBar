using Microsoft.UI.Dispatching;

namespace WinStatusBar.Views.Panels;

/// <summary>Cadência independente do intervalo dos sensores. Não acumula disparos na pausa.</summary>
internal sealed class PanelRefresh
{
    private readonly DispatcherQueueTimer _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();

    public PanelRefresh(int seconds, Action refresh)
    {
        _timer.Interval = TimeSpan.FromSeconds(seconds);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) =>
        {
            if (_timer.IsRunning && !Core.Presence.Away) refresh();
        };
    }

    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();
}

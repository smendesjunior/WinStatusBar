using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinStatusBar.Core.Metrics;
using WinStatusBar.Services;

namespace WinStatusBar.Views.Panels;

internal sealed class BatteryDetailsPanel : IDetailsPanel
{
    private readonly MonitoringHub _hub;
    private readonly TextBlock _status = PanelKit.Caption("", 12);
    private readonly TextBlock _level = AreaChart.Text();
    private readonly TextBlock _time = PanelKit.Caption("", 13);
    private readonly Grid _specs = new();
    private readonly Dictionary<string, TextBlock> _fields = new();
    private readonly BatteryPowerControls _power = new();
    private readonly BatteryHistoryChart _history;
    private bool _open, _disposed, _loading;
    private static readonly HardwareCache<List<(string Label, string Value)>> Details = new(TimeSpan.FromMinutes(5), rows => rows.Count > 0);
    private DateTime _loaded;
    private int _generation;

    private bool CanRead => _hub.LastBattery?.Present == true &&
        !((App)Application.Current).Settings.Current.HiddenModules.Contains("battery");
    private List<(string Label, string Value)> _details = [];
    public FrameworkElement Content { get; }

    public BatteryDetailsPanel(MonitoringHub hub)
    {
        _hub = hub;
        _history = new BatteryHistoryChart();
        var body = new StackPanel { Spacing = 8 };
        _level.FontSize = 22;
        body.Children.Add(PanelKit.Header(Localization.T("Bateria"), _status, _level));
        body.Children.Add(_history.Content);
        var live = new StackPanel { Spacing = 6 };
        live.Children.Add(PanelKit.FieldRow(_fields, Localization.T("Potência"), Localization.T("Saúde")));
        live.Children.Add(PanelKit.FieldRow(_fields, Localization.T("Ciclos"), Localization.T("Economia")));
        live.Children.Add(_time);
        body.Children.Add(PanelKit.Summary(live, _specs));
        _power.Content.Visibility = ((App)Application.Current).Settings.Current.BatteryPowerControlsVisible ? Visibility.Visible : Visibility.Collapsed;
        body.Children.Add(_power.Content);
        Content = PanelKit.Body(body);
    }

    public void Start()
    {
        if (_disposed || _open) return;
        _open = true;
        _power.Content.Visibility = ((App)Application.Current).Settings.Current.BatteryPowerControlsVisible ? Visibility.Visible : Visibility.Collapsed;
        _hub.BatterySampled += Render;
        Render();
        _ = _power.RefreshAsync();
    }

    /// <summary>Detalhes da bateria (WMI), modos de energia e o relatório do powercfg, lidos antes do clique.</summary>
    public void Prewarm()
    {
        if (_open || _disposed || !CanRead) return;
        EnsureDetails();
        _ = _power.RefreshAsync();
        _history.Render();
    }

    private void EnsureDetails()
    {
        if (_generation != HardwareCache.Generation)
        {
            _generation = HardwareCache.Generation;
            _loaded = default;
            _details = [];
        }
        if (!_loading && DateTime.UtcNow - _loaded > (_details.Count > 0 ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(30)))
            _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        try
        {
            int generation = HardwareCache.Generation;
            var rows = await Details.GetAsync(() => Task.Run(BatteryMetricsProvider.ReadDetails));
            if (_disposed || generation != HardwareCache.Generation) return;
            _details = rows;
            _loaded = DateTime.UtcNow;
            if (_open && !_disposed) Render();
        }
        finally { _loading = false; }
    }

    private void Render()
    {
        if (!_open || _disposed || _hub.LastBattery is not { } b) return;
        _history.Content.Visibility = CanRead ? Visibility.Visible : Visibility.Collapsed;
        if (CanRead) EnsureDetails();
        else _details = [];
        _status.Text = _hub.ViewModel.BatteryStatus;
        _level.Text = _hub.ViewModel.BatteryText;
        _time.Text = _hub.ViewModel.BatteryTime;

        _fields[Localization.T("Potência")].Text = b.RateMilliwatts is int rate ? $"{rate / 1000d:+0.0;-0.0;0.0} W" : "—";
        _fields[Localization.T("Economia")].Text = Localization.T(b.Saver ? "Ativada" : "Desativada");
        _fields[Localization.T("Saúde")].Text = _details.FirstOrDefault(r => r.Label == "Saúde estimada").Value ?? "—";
        _fields[Localization.T("Ciclos")].Text = _details.FirstOrDefault(r => r.Label == "Ciclos de carga").Value ?? "—";
        foreach (string label in new[] { "Saúde", "Ciclos", "Potência" })
            if (_fields[Localization.T(label)].Parent is FrameworkElement field)
                field.Visibility = _fields[Localization.T(label)].Text == "—" ? Visibility.Collapsed : Visibility.Visible;
        var rows = _details.Where(r => r.Label is not ("Saúde estimada" or "Ciclos de carga"))
            .Select(r =>
            {
                // Localize o nome sem o índice para não perder a tradução na segunda bateria.
                int index = r.Label.LastIndexOf(" (", StringComparison.Ordinal);
                string label = index < 0 ? r.Label : r.Label[..index];
                label = label switch
                {
                    "Capacidade de projeto" => "Projeto", "Capacidade de carga completa" => "Carga completa",
                    "Número de série" => "Série", "Saúde estimada" => "Saúde", "Ciclos de carga" => "Ciclos", _ => label
                };
                return (Localization.T(label) + (index < 0 ? "" : r.Label[index..]), r.Value);
            });
        PanelKit.FillSpecs(_specs, rows);
        if (CanRead) _history.Render();
    }

    public void Stop() { _power.Stop(); if (!_open) return; _open = false; _hub.BatterySampled -= Render; }
    public void Dispose() { Stop(); _disposed = true; }
}

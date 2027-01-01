using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinStatusBar.Core.Metrics;
using WinStatusBar.Services;

namespace WinStatusBar.Views.Panels;

internal sealed class ConnectionEvents
{
    private readonly ConnectionHistory _history;
    private readonly ToggleSwitch _record = new() { Header = Localization.T("Registrar neste computador") };
    private readonly TextBlock _rows = PanelKit.Caption("", 12);
    private readonly TextBlock _message = PanelKit.Caption("", 12);
    private readonly Button _export = PanelKit.Small(new Button { Content = Localization.T("Exportar…") });
    private readonly Button _clear = PanelKit.Small(new Button { Content = Localization.T("Apagar eventos") });
    private bool _filling;
    public Expander Root { get; } = new()
    {
        Header = Localization.T("Eventos da conexão"), HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
    };

    public ConnectionEvents(ConnectionHistory history)
    {
        _history = history;
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(_record);
        body.Children.Add(PanelKit.Caption(Localization.T("Até 100 períodos nas últimas 24 h. Registra os tipos de link ativos, sem nomes ou endereços. Não verifica acesso à internet.")));
        body.Children.Add(_message);
        body.Children.Add(new ScrollViewer { Content = _rows, MaxHeight = 160, IsTabStop = true });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(_export);
        buttons.Children.Add(_clear);
        body.Children.Add(buttons);
        Root.Content = body;
        Root.Expanding += (_, _) => Render();
        _record.Toggled += (_, _) =>
        {
            if (_filling) return;
            _history.SetEnabled(_record.IsOn, DateTimeOffset.UtcNow);
            Render();
        };
        _clear.Click += (_, _) => { _history.Clear(DateTimeOffset.UtcNow); Render(); };
        _export.Click += async (_, _) => await ExportAsync();
    }

    public void Refresh() { if (Root.IsExpanded) Render(); }

    private void Render()
    {
        var (enabled, error, periods) = _history.Snapshot(DateTimeOffset.UtcNow);
        _filling = true;
        try { _record.IsOn = enabled; }
        finally { _filling = false; }
        _rows.Text = periods.Length > 0 ? Format(periods) : Localization.T("Nenhum período registrado.");
        _message.Text = error ? Localization.T("Não foi possível ler ou salvar o histórico local.") : "";
        _clear.IsEnabled = error || periods.Length > 0;
        _export.IsEnabled = periods.Length > 0;
    }

    private static string Format(ConnectionPeriod[] periods) => string.Join(Environment.NewLine,
        periods.Reverse().Select(p => $"{p.Start.ToLocalTime():dd/MM HH:mm:ss} · {Label(p.Media)} · {(p.End - p.Start).TotalSeconds:0} s"));

    private static string Label(ConnectionMedia media)
    {
        if (media == ConnectionMedia.Disconnected) return Localization.T("Sem conexão");
        if (media == ConnectionMedia.Gap) return Localization.T("Sem leitura");
        List<string> links = [];
        if (media.HasFlag(ConnectionMedia.Wifi)) links.Add("Wi-Fi");
        if (media.HasFlag(ConnectionMedia.Ethernet)) links.Add("Ethernet");
        if (media.HasFlag(ConnectionMedia.Other)) links.Add(Localization.T("Outro link"));
        return string.Join(" + ", links);
    }

    private async Task ExportAsync()
    {
        try
        {
            var periods = _history.Snapshot(DateTimeOffset.UtcNow).Periods;
            if (periods.Length == 0 || Root.XamlRoot is not { } root) return;
            var picker = new FileSavePicker { SuggestedFileName = "eventos-conexao" };
            picker.FileTypeChoices.Add(Localization.T("Texto"), [".txt"]);
            var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(root.ContentIslandEnvironment.AppWindowId);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            var file = await picker.PickSaveFileAsync();
            if (file?.FileType.Equals(".txt", StringComparison.OrdinalIgnoreCase) == true)
                await FileIO.WriteTextAsync(file, Format(periods));
        }
        catch (Exception) { _message.Text = Localization.T("Não foi possível exportar os eventos."); }
    }
}

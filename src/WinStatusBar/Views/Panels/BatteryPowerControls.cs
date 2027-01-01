using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinStatusBar.Core.Metrics;
using WinStatusBar.Services;

namespace WinStatusBar.Views.Panels;

internal sealed class BatteryPowerControls
{
    public StackPanel Content { get; } = new() { Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
    private readonly ComboBox _ac = new(), _dc = new(), _threshold = new();
    private readonly ToggleSwitch _dim = new();
    private readonly TextBlock _feedback = PanelKit.Caption("");
    private readonly PowerPreferenceSession _session = new();
    private uint _dimValue = 70;

    public BatteryPowerControls()
    {
        var columns = new Grid { ColumnSpacing = 18 };
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        var modes = new StackPanel { Spacing = 4 };
        var saver = new StackPanel { Spacing = 6 };
        modes.Children.Add(PanelKit.Title(Localization.T("Modo de energia")));
        saver.Children.Add(PanelKit.Title(Localization.T("Economia de energia")));
        foreach (var box in new[] { _ac, _dc })
        {
            box.FontSize = 12; box.MinHeight = 28; box.HorizontalAlignment = HorizontalAlignment.Stretch;
            foreach (string name in new[] { "Melhor eficiência energética", "Equilibrado", "Desempenho máximo" }) box.Items.Add(Localization.T(name));
        }
        modes.Children.Add(PanelKit.Caption(Localization.T("Conectado"), 12)); modes.Children.Add(_ac);
        modes.Children.Add(PanelKit.Caption(Localization.T("Na bateria"), 12)); modes.Children.Add(_dc);
        var always = new HyperlinkButton { Content = Localization.T("Sempre usar economia ↗"), FontSize = 12, Padding = new Thickness(0), MinHeight = 24 };
        ToolTipService.SetToolTip(always, Localization.T("Configurar no Windows"));
        always.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:batterysaver-settings"));
        saver.Children.Add(always);
        foreach (int value in new[] { 0, 10, 20, 30, 40, 50, 100 })
            _threshold.Items.Add(new ComboBoxItem { Content = Localization.T(value == 0 ? "Nunca" : value == 100 ? "Sempre" : value + "%"), Tag = (uint)value });
        _threshold.FontSize = 12; _threshold.MinHeight = 28;
        saver.Children.Add(Row("Ativar em", _threshold));
        _dim.MinWidth = 0; _dim.OnContent = ""; _dim.OffContent = "";
        saver.Children.Add(Row("Reduzir brilho", _dim));
        columns.Children.Add(modes); Grid.SetColumn(saver, 1); columns.Children.Add(saver);
        Content.Children.Add(columns);
        _feedback.Visibility = Visibility.Collapsed;
        Content.Children.Add(_feedback);
        Disable();
        _ac.SelectionChanged += async (_, _) => await ChangeModeAsync(_ac, true);
        _dc.SelectionChanged += async (_, _) => await ChangeModeAsync(_dc, false);
        _threshold.SelectionChanged += async (_, _) =>
        {
            if (_threshold.IsEnabled && _threshold.SelectedItem is ComboBoxItem { Tag: uint value } &&
                _session.TakeChange(p => p.Threshold is uint previous && previous != value))
                await ChangeAsync(() => WindowsPowerPreferences.SetThreshold(value));
        };
        _dim.Toggled += async (_, _) =>
        {
            bool on = _dim.IsOn;
            if (_dim.IsEnabled && _session.TakeChange(p => p.Brightness is uint b && (b < 100) != on))
                await ChangeAsync(() => WindowsPowerPreferences.SetDim(on, _dimValue));
        };
    }

    private Task ChangeModeAsync(ComboBox box, bool ac)
    {
        int index = box.SelectedIndex;
        if (!box.IsEnabled || index < 0 || index >= WindowsPowerPreferences.Modes.Length ||
            !_session.TakeChange(p => (ac ? p.AcMode : p.DcMode) is Guid previous && previous != WindowsPowerPreferences.Modes[index]))
            return Task.CompletedTask;
        return ChangeAsync(() => WindowsPowerPreferences.SetMode(ac, index));
    }

    private void Disable() => _ac.IsEnabled = _dc.IsEnabled = _threshold.IsEnabled = _dim.IsEnabled = false;
    public void Stop() { _session.BeginRead(); Disable(); }

    public async Task RefreshAsync()
    {
        long generation = _session.BeginRead();
        Disable();
        try
        {
            var value = await Task.Run(WindowsPowerPreferences.Read);
            _session.Publish(generation, value, Apply);
        }
        catch (Exception ex)
        {
            if (!_session.Current(generation)) return;
            Disable();
            _feedback.Text = Localization.T("Use as configurações do Windows neste computador.");
            _feedback.Visibility = Visibility.Visible;
            App.Log("Preferências de energia: " + ex.Message);
        }
    }

    private void Apply(PowerPreferences p)
    {
        _ac.SelectedIndex = p.AcMode is Guid ac ? Array.IndexOf(WindowsPowerPreferences.Modes, ac) : -1;
        _dc.SelectedIndex = p.DcMode is Guid dc ? Array.IndexOf(WindowsPowerPreferences.Modes, dc) : -1;
        if (p.Threshold is uint threshold)
        {
            var item = _threshold.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (uint)i.Tag == threshold);
            if (item is null) { item = new ComboBoxItem { Content = threshold + "%", Tag = threshold }; _threshold.Items.Add(item); }
            _threshold.SelectedItem = item;
        }
        else _threshold.SelectedIndex = -1;
        _dim.IsOn = p.Brightness is < 100;
        if (p.Brightness is > 0 and < 100) _dimValue = p.Brightness.Value;
        _ac.IsEnabled = _ac.SelectedIndex >= 0;
        _dc.IsEnabled = _dc.SelectedIndex >= 0;
        _threshold.IsEnabled = p.Threshold is not null;
        _dim.IsEnabled = p.Brightness is not null;
    }

    private async Task ChangeAsync(Action change)
    {
        try { change(); _feedback.Text = Localization.T("Alteração aplicada no Windows."); }
        catch (PartialPowerChangeException ex) { _feedback.Text = Localization.T(ex.Message); App.Log("Alterar energia: " + ex); }
        catch (Exception ex) { _feedback.Text = Localization.T("O Windows não permitiu esta alteração. Use as configurações do Windows."); App.Log("Alterar energia: " + ex.Message); }
        _feedback.Visibility = Visibility.Visible;
        await RefreshAsync();
    }

    private static Grid Row(string title, FrameworkElement control)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = PanelKit.Caption(Localization.T(title), 12); text.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(text); Grid.SetColumn(control, 1); row.Children.Add(control);
        return row;
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using WinStatusBar.Core.Ai;
using WinStatusBar.Services;
using WinStatusBar.Views.Panels;
namespace WinStatusBar.Views;

internal sealed class ApiTokenChart : StackPanel
{
    private readonly string _kind;
    private readonly Canvas _plot = new() { Height = 75, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly TextBlock _scale = PanelKit.Caption("", 11);
    private readonly TextBlock _dates = PanelKit.Caption("", 11);
    private readonly ToolTip _tip = new();
    private readonly TextBlock _expired = PanelKit.Caption(Localization.T("O dia escolhido saiu do período. Exibindo o dia mais recente."), 11);
    private DateOnly? _chosen;
    private bool _updating;
    private IReadOnlyList<ApiUsageDay> _days = [];
    private readonly Brush _input = PanelKit.Res("TextFillColorPrimaryBrush");
    private readonly Brush _output = PanelKit.Res("AccentTextFillColorPrimaryBrush");
    private readonly ComboBox _details = new() { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Por dia" };
    public ApiTokenChart(string kind = "Tokens")
    {
        _kind = kind;
        if (kind != "Tokens") _plot.Height = 45;
        Spacing = 4;
        Children.Add(_scale); Children.Add(_plot); Children.Add(_dates);
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        legend.Children.Add(new TextBlock { Text = "━ Entrada", Foreground = _input, FontSize = 12 });
        legend.Children.Add(new TextBlock { Text = "┄ Saída", Foreground = _output, FontSize = 12 });
        if (kind == "Tokens") Children.Add(legend);
        AutomationProperties.SetName(_details, kind switch { "Tokens" => "Tokens por dia", "Costs" => "Gastos por dia", _ => "Requisições por dia" });
        Children.Add(_details);
        _expired.Visibility = Visibility.Collapsed;
        _expired.TextWrapping = TextWrapping.Wrap;
        Children.Add(_expired);
        _details.SelectionChanged += (_, _) =>
        {
            if (_updating) return;
            int index = _details.SelectedIndex - 1;
            _chosen = index >= 0 && index < _days.Count ? DateOnly.FromDateTime(_days[index].Date.UtcDateTime) : null;
            _expired.Visibility = Visibility.Collapsed;
        };
        ToolTipService.SetToolTip(_plot, _tip);
        _plot.SizeChanged += (_, _) => Draw();
        _plot.PointerMoved += (_, e) =>
        {
            if (_days.Count == 0 || _plot.ActualWidth <= 0) return;
            int index = UsageChartGeometry.Index(e.GetCurrentPoint(_plot).Position.X, _plot.ActualWidth, _days.Count, _kind == "Requests");
            _tip.Content = Describe(_days[index]);
            _tip.IsOpen = true;
        };
        _plot.PointerExited += (_, _) => _tip.IsOpen = false;
        Unloaded += (_, _) => _tip.IsOpen = false;
    }
    private string Describe(ApiUsageDay day)
    {
        string value = _kind switch
        {
            "Costs" when day.HasCosts => $"US$ {day.Cost:N4}",
            "Tokens" when day.HasUsage => $"Entrada {day.Input:N0} · Saída {day.Output:N0}",
            "Requests" when day.HasRequests => $"{day.Requests:N0} requisições",
            _ => "Sem leitura"
        };
        return $"{day.Date.UtcDateTime:dd/MM} UTC · {value}";
    }

    public void Update(IReadOnlyList<ApiUsageDay> days)
    {
        if (_days.SequenceEqual(days)) return;
        _tip.IsOpen = false;
        _tip.Content = null;
        _days = days.ToArray();
        var selection = UsageChartGeometry.Selection(_days, _chosen);
        if (selection.Index <= 0) _chosen = null;
        _updating = true;
        try
        {
            _details.ItemsSource = days.Count == 0 ? Array.Empty<string>() :
                _days.Select(Describe).Prepend(Localization.T("Mais recente") + " · " + Describe(_days[^1])).ToArray();
            _details.SelectedIndex = selection.Index;
            _expired.Visibility = selection.Expired ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _updating = false; }
        Draw();
    }
    private void Draw()
    {
        _plot.Children.Clear();
        if (_days.Count == 0) { _scale.Text = _dates.Text = ""; return; }
        double width = _plot.ActualWidth;
        double max = Math.Max(_kind == "Costs" ? 0.01 : 1, _days.Max(d => _kind == "Costs" ? (double)d.Cost : _kind == "Requests" ? d.Requests : Math.Max(d.Input, d.Output)));
        _scale.Text = _kind == "Costs" ? $"US$ {max:N2}/dia" : $"{max:N0} " + (_kind == "Requests" ? "requisições/dia" : "tokens/dia");
        _dates.Text = $"{_days[0].Date.UtcDateTime:dd/MM} — {_days[^1].Date.UtcDateTime:dd/MM}";
        if (width <= 0) return;
        double bottom = _plot.Height - 5;
        foreach (double y in new[] { 5d, bottom / 2, bottom })
            _plot.Children.Add(new Line { X1 = 0, X2 = width, Y1 = y, Y2 = y, Stroke = PanelKit.Res("DividerStrokeColorDefaultBrush"), StrokeThickness = 1 });
        if (_kind == "Requests")
        {
            double step = width / _days.Count;
            for (int i = 0; i < _days.Count; i++)
            {
                if (!_days[i].HasRequests) continue;
                double height = UsageChartGeometry.BarHeight(_days[i].Requests, max, bottom - 5);
                if (height <= 0) continue;
                var bar = new Rectangle { Width = Math.Max(1, step - 3), Height = height, RadiusX = 2, RadiusY = 2, Fill = PanelKit.Res("AccentFillColorDefaultBrush"), IsHitTestVisible = false };
                Canvas.SetLeft(bar, i * step); Canvas.SetTop(bar, bottom - height); _plot.Children.Add(bar);
            }
            return;
        }
        foreach (bool input in _kind == "Tokens" ? new[] { true, false } : new[] { true })
        {
            Brush brush = _kind == "Costs" ? PanelKit.Res("AccentFillColorDefaultBrush") : input ? _input : _output;
            Polyline? line = null;
            Point? last = null;
            void Dot(Point point)
            {
                var dot = new Ellipse { Width = 7, Height = 7, Stroke = brush, StrokeThickness = 1.8, Fill = PanelKit.Res("CardBackgroundFillColorDefaultBrush"), IsHitTestVisible = false };
                Canvas.SetLeft(dot, point.X - 3.5); Canvas.SetTop(dot, point.Y - 3.5); _plot.Children.Add(dot);
            }
            for (int i = 0; i < _days.Count; i++)
            {
                if (_kind == "Costs" ? !_days[i].HasCosts : !_days[i].HasUsage)
                {
                    if (line?.Points.Count == 1) Dot(line.Points[0]);
                    line = null;
                    continue;
                }
                if (line is null)
                {
                    line = new Polyline { Stroke = brush, StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
                    if (!input) line.StrokeDashArray = new DoubleCollection { 3, 2 };
                    _plot.Children.Add(line);
                }
                double value = _kind == "Costs" ? (double)_days[i].Cost : input ? _days[i].Input : _days[i].Output;
                last = new Point(4 + (width - 8) * i / Math.Max(1, _days.Count - 1), bottom - (bottom - 5) * value / max);
                line.Points.Add(last.Value);
            }
            if (last is { } point && line is not null) Dot(point);
        }
    }
}

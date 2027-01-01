using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System.Runtime.CompilerServices;
using Windows.Foundation;
using Windows.UI;
using WinStatusBar.Core.Metrics;

namespace WinStatusBar.Views.Panels;

/// <summary>
/// Peças visuais comuns dos painéis da barra (CPU, memória, GPU, rede), no estilo do Gerenciador de Tarefas
/// do Windows 11: título 18, rótulos 12 secundários, valores 17 regulares, especificações em "Rótulo: valor".
/// </summary>
internal static class PanelKit
{
    /// <summary>Largura útil dos painéis, sem margem, borda ou barra de rolagem.</summary>
    public const double Width = 480;
    public const double OuterCornerRadius = 8;
    public const double ScrollBarSpace = 20;
    private static readonly ConditionalWeakTable<Panel, ScrollViewer> ScrollHosts = new();

    public static Brush Res(string key) => WinStatusBar.Services.ThemeBrushes.Get(key);

    /// <summary>
    /// Botão pequeno padrão de todos os painéis e menus da barra: mesma altura (32), fonte (12) e preenchimento,
    /// para os botões lado a lado nunca ficarem de tamanhos diferentes.
    /// </summary>
    public static T Small<T>(T button) where T : Control
    {
        button.FontSize = 12; button.MinHeight = 32; button.Padding = new Thickness(10, 6, 10, 6);
        button.VerticalAlignment = VerticalAlignment.Center;
        return button;
    }

    public static Color Accent()
        => (Res("AccentFillColorDefaultBrush") as SolidColorBrush)?.Color ?? Color.FromArgb(255, 0, 120, 212);

    public static TextBlock Title(string text) => new() { Text = text, FontSize = 15 };

    public static TextBlock Caption(string text, double size = 11) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Res("TextFillColorSecondaryBrush"),
    };

    public static TextBlock Dot() => new() { Text = "•", FontSize = 13, Foreground = Res("TextFillColorTertiaryBrush") };

    /// <summary>Cabeçalho: título à esquerda, subtítulo (ex.: nome do processador) abaixo, e um texto/elemento à direita.</summary>
    public static Grid Header(string title, TextBlock subtitle, FrameworkElement? right = null)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Spacing = 0 };
        left.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        left.Children.Add(subtitle);
        grid.Children.Add(left);
        if (right is not null) { right.VerticalAlignment = VerticalAlignment.Top; Grid.SetColumn(right, 1); grid.Children.Add(right); }
        return grid;
    }

    /// <summary>Reserva a faixa da barra de rolagem do WinUI mesmo quando ela se expande sob o ponteiro.</summary>
    public static ScrollViewer Body(Panel content, double contentWidth = Width, StackPanel? summaryHost = null)
    {
        var scroll = new ScrollViewer
        {
            Content = content, Width = contentWidth + ScrollBarSpace, MaxHeight = 650,
            Padding = new Thickness(0, 0, ScrollBarSpace, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
        };
        // Na pré-carga o template do ScrollViewer ainda não existe. A rede tem o resumo em uma das duas páginas.
        ScrollHosts.Add(summaryHost ?? content, scroll);
        return scroll;
    }

    /// <summary>Linha de leituras lado a lado (rótulo 12 secundário, valor 17 regular), registrando os valores em <paramref name="fields"/>.</summary>
    /// A linha ocupa a largura da coluna em partes iguais e um valor longo quebra linha: antes era uma pilha horizontal
    /// sem limite, e um valor longo (ex.: velocidade com o núcleo mais rápido) empurrava as especificações para fora.
    public static Grid FieldRow(Dictionary<string, TextBlock> fields, params string[] labels)
    {
        var row = new Grid { ColumnSpacing = 16 };
        int col = 0;
        foreach (var label in labels)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var panel = new StackPanel();
            // Pedido de 15/11/2026: nenhuma linha quebrada nos painéis (o painel cresce; "…" só passando de 760).
            var caption = Caption(label, 12); caption.TextWrapping = TextWrapping.NoWrap; caption.TextTrimming = TextTrimming.CharacterEllipsis;
            var value = new TextBlock { Text = "—", FontSize = 17, LineHeight = 22, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
            panel.Children.Add(caption); panel.Children.Add(value);
            fields[label] = value;
            Grid.SetColumn(panel, col++);
            row.Children.Add(panel);
        }
        return row;
    }

    /// <summary>Leituras ao vivo à esquerda e especificações à direita, como no Gerenciador de Tarefas.</summary>
    public static Grid Summary(FrameworkElement live, FrameworkElement specs)
    {
        // Leituras com a largura do que mostram; as especificações ficam com todo o resto. Proporção fixa não servia: o Wi-Fi e a GPU têm poucas leituras e muitas
        // especificações longas (SSID, IPv6, local físico), e a CPU o contrário.
        var grid = new Grid { ColumnSpacing = 20, Margin = new Thickness(0, 12, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(specs, 1);
        grid.Children.Add(live); grid.Children.Add(specs);
        return grid;
    }

    /// <summary>
    /// Pedido de 15/11/2026: nenhuma linha quebrada, nenhum texto encurtado e nenhum espaço vazio sobrando. O painel
    /// fica com a largura natural de leituras + especificações (cada texto numa linha), no mínimo 480 e no máximo 760;
    /// gráficos e listas acompanham essa largura. Medir o painel inteiro não serve: gráficos pedem toda a largura dada.
    /// </summary>
    public static void FitToSummary(FrameworkElement specsHost)
    {
        if (specsHost.Parent is not Grid summary || summary.Parent is not StackPanel body ||
            !ScrollHosts.TryGetValue(body, out var scroll)) return;
        summary.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double needed = summary.DesiredSize.Width + body.Padding.Left + body.Padding.Right;
        scroll.Width = Math.Clamp(Math.Ceiling(needed), Width, MaxPanelWidth) + ScrollBarSpace;
    }

    public const double MaxPanelWidth = 760;
    private static void FitOnLoaded(object sender, RoutedEventArgs e) => FitToSummary((FrameworkElement)sender);

    /// <summary>Especificações "Rótulo:  valor" com a coluna de rótulos alinhada pelo maior texto.</summary>
    public static void FillSpecs(Grid host, IEnumerable<(string Label, string Value)> rows)
    {
        host.Children.Clear(); host.RowDefinitions.Clear(); host.ColumnDefinitions.Clear();
        host.Loaded -= FitOnLoaded; host.Loaded += FitOnLoaded;
        host.ColumnSpacing = 10; host.RowSpacing = 3;
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        host.ColumnDefinitions.Add(new ColumnDefinition());
        int r = 0;
        foreach (var (label, value) in rows)
        {
            host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // Pedido de 15/11/2026: nenhuma linha quebrada. Rótulo inteiro numa linha; valor numa linha, com "…" se não
            // couber e o texto completo na dica ao passar o mouse.
            var l = Caption(label + ":", 12); l.TextWrapping = TextWrapping.NoWrap;
            var v = new TextBlock { Text = value, FontSize = 12, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTipService.SetToolTip(v, value);
            Grid.SetRow(l, r); Grid.SetRow(v, r); Grid.SetColumn(v, 1);
            host.Children.Add(l); host.Children.Add(v);
            r++;
        }
        FitToSummary(host); // já na tela (especificações atualizadas): ajusta agora; senão, no Loaded
    }

    internal static (double Width, double Height)? AvailableSpace(Flyout flyout)
    {
        if (flyout.Target?.XamlRoot is not { ContentIslandEnvironment: { } island } root || root.RasterizationScale <= 0)
            return null;
        var display = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(island.AppWindowId, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
        return display is null ? null : Core.Settings.BarSpace.FlyoutSpace(display.WorkArea.Width, display.WorkArea.Height, root.RasterizationScale);
    }

    /// <summary>Flyout padrão dos painéis e menus da barra, com Desktop Acrylic.</summary>
    public static Flyout CreateFlyout(FrameworkElement content, Action? onOpening = null, Action? onClosed = null)
    {
        var flyout = new Flyout
        {
            Content = content,
            SystemBackdrop = new DesktopAcrylicBackdrop(),
            ShouldConstrainToRootBounds = false,
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight,
        };
        // O painel já reserva a margem direita no próprio ScrollViewer. Os demais menus usam a rolagem do presenter.
        bool panel = content is ScrollViewer;
        const double border = 1;
        var padding = panel ? new Thickness(16, 16, 0, 16) : new Thickness(16);
        double maxWidth = panel ? MaxPanelWidth + ScrollBarSpace + padding.Left + 2 * border + 2 : MaxPanelWidth + 48;
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FlyoutPresenter.BackgroundProperty, new SolidColorBrush(Colors.Transparent)));
        style.Setters.Add(new Setter(FlyoutPresenter.PaddingProperty, padding));
        style.Setters.Add(new Setter(FlyoutPresenter.CornerRadiusProperty, new CornerRadius(OuterCornerRadius)));
        // Contorno fino e sombra padrão dos menus do Windows 11 (profundidade sobre o Acrílico).
        style.Setters.Add(new Setter(FlyoutPresenter.BorderBrushProperty, Res("SurfaceStrokeColorDefaultBrush")));
        style.Setters.Add(new Setter(FlyoutPresenter.BorderThicknessProperty, new Thickness(border)));
        style.Setters.Add(new Setter(FlyoutPresenter.IsDefaultShadowEnabledProperty, true));
        style.Setters.Add(new Setter(FlyoutPresenter.MaxWidthProperty, maxWidth));
        style.Setters.Add(new Setter(ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled));
        style.Setters.Add(new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
        if (panel)
        {
            style.Setters.Add(new Setter(ScrollViewer.VerticalScrollModeProperty, ScrollMode.Disabled));
            style.Setters.Add(new Setter(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
        }
        flyout.FlyoutPresenterStyle = style;
        double naturalHeight = content.MaxHeight;
        flyout.Opening += (_, _) =>
        {
            // Em escala alta os 760 DIPs podem passar da área útil. Limitar o próprio ScrollViewer
            // mantém o trilho dentro da tela e deixa os grids internos recalcularem as colunas.
            if (panel && AvailableSpace(flyout) is { } space)
            {
                content.MaxWidth = Math.Max(1, space.Width - padding.Left - 2 * border);
                content.MaxHeight = Math.Max(1, Math.Min(naturalHeight, space.Height - padding.Top - padding.Bottom - 2 * border));
            }
            content.RequestedTheme = App.IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
            onOpening?.Invoke();
        };
        flyout.Closed += (_, _) => onClosed?.Invoke();
        WinStatusBar.Services.PopupMaterial.FollowAppTheme(flyout, content);
        return flyout;
    }

    public static string Gb(double bytes, string format = "0.0") => (bytes / 1073741824.0).ToString(format) + " GB";

    /// <summary>Taxa em bits por segundo, como o Gerenciador de Tarefas (Kbps/Mbps/Gbps).</summary>
    public static string Bits(double bytesPerSecond)
    {
        double bits = bytesPerSecond * 8;
        return bits >= 1e9 ? $"{bits / 1e9:0.0} Gbps" : bits >= 1e6 ? $"{bits / 1e6:0.0} Mbps" : $"{bits / 1e3:0} Kbps";
    }
}

/// <summary>Painel de detalhes aberto pelo clique num módulo da barra; só trabalha enquanto está aberto.</summary>
internal interface IDetailsPanel : IDisposable
{
    FrameworkElement Content { get; }
    void Start();
    void Stop();
    /// <summary>
    /// Pré-carrega em segundo plano o que demora (especificações, listas de aplicativos, relatórios), com o painel
    /// fechado: o clique mostra tudo na hora e só atualiza por trás. Chamado depois da abertura da barra e a cada 10 min.
    /// </summary>
    void Prewarm() { }
}

/// <summary>Série de um <see cref="AreaChart"/>: valores (mais antigo primeiro), escala máxima e estilo.</summary>
internal sealed record ChartSeries(ChartHistory History, double Max, bool Dashed = false, bool Fill = true, double Opacity = 1);

/// <summary>
/// Cartão com gráfico de área suave (Bézier), degradê na cor de destaque e guias pontilhadas.
/// Cabeçalho livre à esquerda/direita. Usado nos painéis de CPU, memória, GPU e rede.
/// </summary>
internal sealed class AreaChart
{
    private readonly Grid _plot = new();
    private readonly Canvas _curves = new() { IsHitTestVisible = false };
    private readonly CompositeTransform _pan = new() { ScaleX = 1, ScaleY = 1 };
    private readonly ChartScroll _scroll = new();
    private double _scaleFrom = 1, _scaleStart;
    private bool _running;
    private double _step;
    private readonly List<(Microsoft.UI.Xaml.Shapes.Path Area, Microsoft.UI.Xaml.Shapes.Path Line)> _series = new();
    private ChartSeries[] _last = [];
    public Grid Root { get; }
    public StackPanel Left { get; } = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    public StackPanel Right { get; } = new() { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };

    public AreaChart(double height, bool compact = false)
    {
        Root = new Grid
        {
            Padding = compact ? new Thickness(10, 6, 10, 8) : new Thickness(14, 10, 14, 10),
            RowSpacing = compact ? 4 : 8,
            CornerRadius = new CornerRadius(8),
            Background = PanelKit.Res("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = PanelKit.Res("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1),
        };
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
        var head = new Grid();
        head.Children.Add(Left); head.Children.Add(Right);
        Root.Children.Add(head);
        foreach (double level in new[] { 0.25, 0.5, 0.75 })
            _plot.Children.Add(new Line
            {
                Stroke = PanelKit.Res("DividerStrokeColorDefaultBrush"), StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 2, 4 }, VerticalAlignment = VerticalAlignment.Top, Tag = level,
            });
        _curves.RenderTransform = _pan;
        _plot.Children.Add(_curves);
        _plot.SizeChanged += (_, e) =>
        {
            _plot.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            LayoutGuides(e.NewSize);
            Draw();
            Sync();
        };
        _plot.Loaded += (_, _) => { Draw(); Sync(); };
        _plot.Unloaded += (_, _) => Stop();
        AnimationGate.Watch(_plot, Sync);
        Grid.SetRow(_plot, 1);
        Root.Children.Add(_plot);
    }

    private void LayoutGuides(Size size)
    {
        foreach (var g in _plot.Children.OfType<Line>())
        {
            g.X2 = size.Width;
            g.Margin = new Thickness(0, 4 + (size.Height - 5) * (1 - (double)g.Tag), 0, 0);
        }
    }

    public void Update(params ChartSeries[] series)
    {
        // O painel também recebe notificações de CPU entre duas leituras da GPU.
        if (Unchanged(series)) return;
        if (_running && series.Length == _last.Length)
        {
            // A escala de rede muda quando um pico entra ou sai da janela.
            if (series[0].Max != _last[0].Max && _last[0].Max > 0 && series[0].Max > 0)
            {
                _scaleFrom = Math.Clamp(_pan.ScaleY * series[0].Max / _last[0].Max, .5, 2);
                _scaleStart = FrameClock.Now;
            }
            for (int i = 0; i < series.Length; ++i)
                if (series[i].Dashed) AdvanceDash(i, series[i].History);
        }
        _last = series;
        if (!_plot.IsLoaded) return;
        Draw();
        Sync();
    }

    private bool Unchanged(ChartSeries[] series)
    {
        if (series.Length != _last.Length) return false;
        for (int i = 0; i < series.Length; ++i)
            if (series[i].History.Sequence != _last[i].History.Sequence ||
                series[i].History.UpdatedMs != _last[i].History.UpdatedMs ||
                series[i].Max != _last[i].Max) return false;
        return true;
    }

    private void AdvanceDash(int index, ChartHistory next)
    {
        // A origem do tracejado acompanha a curva mesmo ao descartar o primeiro trecho.
        var previous = _last[index];
        var h = previous.History;
        long dropped = (next.Sequence - next.Values.Length) - (h.Sequence - h.Values.Length);
        if (dropped <= 0 || dropped >= h.Values.Length || previous.Max <= 0) return;
        var line = _series[index].Line;
        double height = _plot.ActualHeight - 5;
        double length = 0;
        for (int i = 0; i < dropped; i++)
        {
            if (!double.IsFinite(h.Values[i]) || !double.IsFinite(h.Values[i + 1])) continue;
            double a = Math.Clamp(h.Values[i] / previous.Max, 0, 1);
            double b = Math.Clamp(h.Values[i + 1] / previous.Max, 0, 1);
            length += ChartScroll.SegmentLength(_step, (b - a) * height);
        }
        line.StrokeDashOffset = (line.StrokeDashOffset + length / line.StrokeThickness) % 5;
    }

    private void Sync()
    {
        if (!_plot.IsLoaded || _step <= 0 || _last.Length == 0 ||
            _last[0].History.Values.Length < 2 || !AnimationGate.Allowed)
        {
            Stop();
            return;
        }
        double now = FrameClock.Now;
        _scroll.Update(_last[0].History, now, Environment.TickCount64);
        if (_running || _scroll.Expired(now)) OnFrame(now);
        else
        {
            _running = true;
            FrameClock.Add(_plot, OnFrame, chart: true);
        }
    }

    private void OnFrame(double now)
    {
        // Uma única translação fracionária para os traços e o preenchimento. O recorte e as guias ficam imóveis.
        _pan.TranslateX = (_scroll.Remaining(now) - ChartHistory.Margin) * _step;
        if (_scaleFrom != 1)
        {
            double t = Math.Clamp((now - _scaleStart) / .22, 0, 1);
            _pan.ScaleY = Math.Pow(_scaleFrom, 1 - t * t * (3 - 2 * t));
            if (t == 1) _scaleFrom = 1;
        }
        if (_scroll.Expired(now)) Stop();
    }

    private void Stop()
    {
        if (_running) FrameClock.Remove(OnFrame);
        _running = false;
        _scroll.Reset();
        _scaleFrom = _pan.ScaleY = 1;
        _pan.TranslateX = -ChartHistory.Margin * _step;
    }

    private void Draw()
    {
        double w = _plot.ActualWidth, h = _plot.ActualHeight;
        _step = w / (ChartHistory.Window - 1);
        _pan.CenterY = h - 1;
        var accent = PanelKit.Accent();
        while (_series.Count < _last.Length)
        {
            var area = new Microsoft.UI.Xaml.Shapes.Path();
            var line = new Microsoft.UI.Xaml.Shapes.Path { StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
            _curves.Children.Add(area); _curves.Children.Add(line);
            _series.Add((area, line));
        }
        for (int i = 0; i < _series.Count; i++)
        {
            var (area, line) = _series[i];
            if (i >= _last.Length || w <= 0 || h <= 0 || _last[i].History.Values.Length < 2) { area.Data = null; line.Data = null; continue; }
            var s = _last[i];
            var stroke = new SolidColorBrush(accent) { Opacity = s.Opacity };
            line.Stroke = stroke;
            line.StrokeDashArray = s.Dashed ? new DoubleCollection { 3, 2 } : null;
            if (s.Fill)
            {
                var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                gradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb((byte)(120 * s.Opacity), accent.R, accent.G, accent.B), Offset = 0 });
                gradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, accent.R, accent.G, accent.B), Offset = 1 });
                area.Fill = gradient;
            }
            else area.Fill = null;
            const double top = 4;
            double bottom = h - 1, max = s.Max <= 0 ? 1 : s.Max;
            double[] values = s.History.Values;
            int first = ChartHistory.Window + ChartHistory.Margin - values.Length;
            var pts = new Point[values.Length];
            for (int k = 0; k < values.Length; ++k)
                pts[k] = new Point((first + k) * _step, bottom - Math.Clamp(values[k] / max, 0, 1) * (bottom - top));
            line.Data = Smooth(pts, close: false, bottom);
            area.Data = s.Fill ? Smooth(pts, close: true, bottom) : null;
        }
    }

    private PathGeometry Smooth(Point[] points, bool close, double bottom)
    {
        var geometry = new PathGeometry();
        int start = 0;
        while (start < points.Length)
        {
            if (!double.IsFinite(points[start].Y)) { start++; continue; }
            int end = start + 1;
            while (end < points.Length && double.IsFinite(points[end].Y)) end++;
            AddRun(geometry, points.AsSpan(start, end - start), close, bottom);
            start = end;
        }
        return geometry;
    }

    private void AddRun(PathGeometry geometry, ReadOnlySpan<Point> p, bool close, double bottom)
    {
        var figure = new PathFigure { StartPoint = close ? new Point(p[0].X, bottom) : p[0], IsClosed = close, IsFilled = close };
        if (close) figure.Segments.Add(new LineSegment { Point = p[0] });
        // Uma medição isolada fica visível como uma marca, sem unir intervalos não observados.
        if (p.Length == 1) figure.Segments.Add(new LineSegment { Point = new Point(p[0].X - 2, p[0].Y) });
        for (int i = 0; i < p.Length - 1; i++)
        {
            // Tangentes horizontais: a próxima amostra nunca altera um trecho já visível.
            Point b = p[i], c = p[i + 1];
            var c1 = new Point(b.X + _step / 3, b.Y);
            var c2 = new Point(c.X - _step / 3, c.Y);
            figure.Segments.Add(new BezierSegment { Point1 = c1, Point2 = c2, Point3 = c });
        }
        if (close) figure.Segments.Add(new LineSegment { Point = new Point(p[^1].X, bottom) });
        geometry.Figures.Add(figure);
    }

    /// <summary>Texto de cabeçalho no tamanho padrão do cartão.</summary>
    public static TextBlock Text(string text = "", bool secondary = false, double size = 13) => new()
    {
        Text = text, FontSize = size, Foreground = secondary ? PanelKit.Res("TextFillColorSecondaryBrush") : PanelKit.Res("TextFillColorPrimaryBrush"),
    };
}

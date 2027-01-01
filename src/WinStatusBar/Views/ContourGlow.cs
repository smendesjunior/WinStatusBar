using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.Graphics.DirectX;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using WinStatusBar.Services;

namespace WinStatusBar.Views;

/// <summary>
/// Brilho do Rainbow Button da Magic UI, traduzido do CSS do componente para o compositor e estendido para 360°.
/// O original usa um gradiente LINEAR contínuo (--color-1, 5, 3, 4, 2) com background-size 200% e a posição animada
/// ("linear infinite"): as cores deslizam na horizontal. Aqui, cada camada é um único gradiente contínuo (sem emendas):
/// • linha: borda leve com o gradiente, no contorno inteiro;
/// • brilho: o mesmo gradiente desfocado, nascendo na borda e esmaecendo para dentro do elemento;
/// • halo: uma faixa curta que desaparece antes dos limites da barra.
/// Duas direções: linha e halo deslizam para um lado e o brilho para o outro, com ciclos de tamanhos diferentes, e o
/// brilho respira devagar; assim o padrão não se repete. Anda pelo relógio único da barra (FrameClock) e respeita
/// "Efeitos de animação" do Windows.
/// Desempenho (09/11/2026): o desfoque é feito uma vez só, numa máscara parada (o contorno desfocado, refeito apenas
/// quando o tamanho, a escala ou a placa de vídeo mudam), e o gradiente desliza por trás dela. Antes, duas camadas com
/// desfoque eram refeitas a cada quadro (165 por segundo, nas duas barras): ~18 a 35% de um núcleo e ~8% da GPU
/// enquanto uma IA trabalhava. O gradiente varia ao longo de centenas de pixels e o desfoque é de poucos pixels, então
/// "gradiente × contorno desfocado" fica igual a "contorno colorido desfocado".
/// </summary>
internal sealed class ContourGlow : IDisposable
{
    /// <summary>Ordem do gradiente do original: color-1, color-5, color-3, color-4, color-2 (hsl(… 100% 63%)).</summary>
    private static readonly Color[] Rainbow =
    [
        Color.FromArgb(255, 255, 66, 66), Color.FromArgb(255, 160, 255, 66), Color.FromArgb(255, 66, 160, 255),
        Color.FromArgb(255, 66, 207, 255), Color.FromArgb(255, 160, 66, 255),
    ];
    /// <summary>Arco-íris "lavado", como o brilho desfocado da referência: no escuro, 25% mais perto do branco; no claro, só 10%.</summary>
    private static Color[] Palette(bool dark) => Rainbow.Select(c => Wash(c, dark ? 0.25 : 0.1)).ToArray();
    private static Color Wash(Color c, double amount) => Color.FromArgb(255,
        (byte)(c.R + (255 - c.R) * amount), (byte)(c.G + (255 - c.G) * amount), (byte)(c.B + (255 - c.B) * amount));
    // Intensidades por tema: no claro, borda mais marcada e cores mais presentes.
    private static float GlowOpacity(bool dark) => dark ? 0.2f : 0.32f;
    private static float LineOpacity(bool dark) => dark ? 0.22f : 0.6f;

    private const float BlurAmount = 5f;        // brilho macio para dentro
    private const float GlowStroke = 13f;       // faixa desfocada sobre a borda: só a metade de dentro aparece
    private const float LineWidth = 1f;
    private const float OuterPad = GlowRim.Pad;
    private const float PixelsPerSecond = 156f; // 1,2× a velocidade anterior (pedido de 08/11/2026)

    private readonly FrameworkElement _element;
    private readonly float _corner;
    private readonly Compositor _c;
    private readonly LayerVisual _root; // camada própria: o compositor a guarda pronta e só a refaz quando o brilho muda
    private readonly ContainerVisual _lineRoot;
    private readonly SpriteVisual _glowRoot, _outerRoot;
    private readonly CompositionDrawingSurface _glowMask, _outerMask;
    private readonly CompositionRoundedRectangleGeometry _geometry;
    private readonly CompositionLinearGradientBrush _lineBrush, _glowBrush, _outerBrush;
    private readonly Canvas _outerHost = new() { IsHitTestVisible = false };
    private readonly InsetClip _clip;
    private ScrollViewer? _viewport;
    private readonly GlowMaskRetry _retry = new();
    private bool _masksReady;
    private float _maskScale;
    private readonly AppBarService _bar;
    private bool _disposed;
    private Vector3 _placed = new(float.NaN);
    private bool _active, _running, _attached;
    private Vector2 _size;

    public bool Enabled { get; set; } = true;

    public ContourGlow(FrameworkElement element, float cornerRadius, AppBarService bar, Grid layout)
    {
        _bar = bar;
        _bar.Positioned += OnPositioned;
        _bar.FullscreenChanged += OnFullscreenChanged;
        _element = element; _corner = cornerRadius;
        _c = ElementCompositionPreview.GetElementVisual(element).Compositor;
        _geometry = _c.CreateRoundedRectangleGeometry();
        _lineBrush = Gradient(); _glowBrush = Gradient(); _outerBrush = Gradient();

        // Dentro do elemento (ele recorta o que passa da própria borda): brilho desfocado e, por cima, a linha.
        _glowRoot = Masked(_glowBrush, out _glowMask);
        _lineRoot = _c.CreateContainerVisual();
        _lineRoot.Children.InsertAtTop(Stroke(_geometry, _lineBrush, LineWidth));
        _root = _c.CreateLayerVisual();
        _root.IsVisible = false;
        _root.Children.InsertAtTop(_glowRoot);
        _root.Children.InsertAtTop(_lineRoot);
        // O halo compartilha a escala da barra e fica fora do ScrollViewer que recorta a pílula.
        _outerRoot = Masked(_outerBrush, out _outerMask);
        _outerRoot.Clip = _clip = _c.CreateInsetClip();
        Grid.SetColumnSpan(_outerHost, Math.Max(1, layout.ColumnDefinitions.Count));
        layout.Children.Add(_outerHost);
        ElementCompositionPreview.SetElementChildVisual(_outerHost, _outerRoot);
        _outerRoot.IsVisible = false;
        // Inscrito só enquanto o elemento está na tela: o evento é estático, e uma barra fechada (troca de monitor,
        // configurações aplicadas) ficaria presa na memória por ele.
        void Loaded()
        {
            if (_disposed) return;
            DeviceReplaced -= OnDeviceReplaced;
            DeviceReplaced += OnDeviceReplaced;
            Attach();
        }
        element.Loaded += (_, _) => Loaded();
        element.Unloaded += (_, _) =>
        {
            DeviceReplaced -= OnDeviceReplaced;
            _attached = false;
            SetViewport(null);
            InvalidateMasks();
            Update(restart: false);
        };
        if (element.IsLoaded) Loaded();
        element.SizeChanged += (_, _) => Update(restart: true);
        element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => Update(restart: false));
        AnimationGate.Watch(element, () => Update(restart: false)); // tela apagada: para; acesa: volta
        element.LayoutUpdated += (_, _) => { if (_running) Place(); };
        UpdateColors();
    }

    // ------------------------------------------------------------------ máscaras desfocadas (Win2D, desenhadas uma vez)
    private static CompositionGraphicsDevice? _graphics;
    private static event Action? DeviceReplaced;

    private static CompositionGraphicsDevice Graphics(Compositor c)
    {
        if (_graphics is not null) return _graphics;
        var canvas = CanvasDevice.GetSharedDevice();
        canvas.DeviceLost += OnDeviceLost;
        _graphics = CanvasComposition.CreateCompositionGraphicsDevice(c, canvas);
        _graphics.RenderingDeviceReplaced += (_, _) => DeviceReplaced?.Invoke();
        return _graphics;
    }

    /// <summary>Placa de vídeo reiniciada (driver, troca de GPU): outro dispositivo, e as máscaras são redesenhadas.</summary>
    private static void OnDeviceLost(CanvasDevice sender, object args)
    {
        sender.DeviceLost -= OnDeviceLost;
        var next = CanvasDevice.GetSharedDevice();
        next.DeviceLost += OnDeviceLost;
        if (_graphics is not null) CanvasComposition.SetCanvasDevice(_graphics, next);
    }

    private void OnDeviceReplaced() => _element.DispatcherQueue?.TryEnqueue(() =>
    {
        if (_disposed) return;
        InvalidateMasks();
        if (_running) Update(restart: true);
    });

    private void InvalidateMasks()
    {
        _masksReady = false;
        _retry.Reset();
        _outerRoot.IsVisible = _glowRoot.IsVisible = false;
    }

    /// <summary>Gradiente (que desliza) visto através de uma máscara parada: o contorno já desfocado.</summary>
    private SpriteVisual Masked(CompositionBrush source, out CompositionDrawingSurface mask)
    {
        mask = Graphics(_c).CreateDrawingSurface2(new Windows.Graphics.SizeInt32 { Width = 1, Height = 1 }, DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Premultiplied);
        var maskBrush = _c.CreateSurfaceBrush(mask);
        maskBrush.Stretch = CompositionStretch.Fill;
        var brush = _c.CreateMaskBrush();
        brush.Source = source;
        brush.Mask = maskBrush;
        var sprite = _c.CreateSpriteVisual();
        sprite.Brush = brush;
        return sprite;
    }

    /// <summary>Contornos desfocados do brilho (por dentro) e do halo (por fora), na escala da tela, só quando mudam.</summary>
    private void DrawMasks(Vector2 size)
    {
        float scale = (float)(_element.XamlRoot?.RasterizationScale ?? 1.0);
        if (_maskScale != scale)
        {
            _maskScale = scale;
            InvalidateMasks();
        }
        if (_masksReady || !_retry.Ready(Environment.TickCount64)) return;
        float corner = Math.Min(_corner, (size.Y - 1) / 2);
        try
        {
            DrawStroke(_glowMask, size, scale, new Vector2(0.5f), size - new Vector2(1f), corner, GlowStroke, BlurAmount);
            var outer = size + new Vector2(2 * OuterPad);
            int width = (int)Math.Ceiling(outer.X * scale), height = (int)Math.Ceiling(outer.Y * scale);
            _outerMask.Resize(new Windows.Graphics.SizeInt32 { Width = width, Height = height });
            var pixels = GlowRim.Create(width, height, size.X, size.Y, Math.Min(_corner, size.Y / 2));
            using (var ds = CanvasComposition.CreateDrawingSession(_outerMask))
            using (var bitmap = CanvasBitmap.CreateFromBytes(ds.Device, pixels, width, height, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized))
            {
                ds.Blend = CanvasBlend.Copy;
                ds.DrawImage(bitmap);
            }
            _masksReady = _glowRoot.IsVisible = true;
            _retry.Reset();
        }
        catch (Exception ex)
        {
            _retry.Failed(Environment.TickCount64);
            App.Log("Brilho do contorno: máscara não desenhada: " + ex.Message);
        }
    }

    private static void DrawStroke(CompositionDrawingSurface surface, Vector2 sizeDip, float scale, Vector2 offset, Vector2 rect, float corner, float stroke, float blur)
    {
        var px = new Windows.Graphics.SizeInt32 { Width = Math.Max(1, (int)Math.Ceiling(sizeDip.X * scale)), Height = Math.Max(1, (int)Math.Ceiling(sizeDip.Y * scale)) };
        surface.Resize(px);
        using var ds = CanvasComposition.CreateDrawingSession(surface);
        ds.Clear(Microsoft.UI.Colors.Transparent);
        using var shape = new CanvasCommandList(ds);
        using (var s = shape.CreateDrawingSession())
        // Como a camada desfocada de antes, do tamanho do elemento: o que passa da borda é cortado antes do desfoque.
        using (s.CreateLayer(1f, new Windows.Foundation.Rect(0, 0, px.Width, px.Height)))
            s.DrawRoundedRectangle(offset.X * scale, offset.Y * scale, rect.X * scale, rect.Y * scale, corner * scale, corner * scale, Microsoft.UI.Colors.White, stroke * scale);
        using var blurred = new GaussianBlurEffect { Source = shape, BlurAmount = blur * scale, BorderMode = EffectBorderMode.Soft, Optimization = EffectOptimization.Quality };
        ds.DrawImage(blurred);
    }

    /// <summary>Gradiente do original, repetido sem emenda (a última cor volta à primeira).</summary>
    private CompositionLinearGradientBrush Gradient()
    {
        var brush = _c.CreateLinearGradientBrush();
        brush.MappingMode = CompositionMappingMode.Absolute;
        brush.ExtendMode = CompositionGradientExtendMode.Wrap;
        for (int i = 0; i <= Rainbow.Length; i++)
            brush.ColorStops.Add(_c.CreateColorGradientStop(i / (float)Rainbow.Length, Rainbow[i % Rainbow.Length]));
        return brush;
    }

    private ShapeVisual Stroke(CompositionGeometry geometry, CompositionBrush brush, float thickness)
    {
        var shape = _c.CreateSpriteShape(geometry);
        shape.StrokeBrush = brush;
        shape.StrokeThickness = thickness;
        var visual = _c.CreateShapeVisual();
        visual.Shapes.Add(shape);
        visual.RelativeSizeAdjustment = Vector2.One;
        return visual;
    }

    private void Attach()
    {
        if (_attached) { Update(restart: true); return; }
        _attached = true;
        ElementCompositionPreview.SetElementChildVisual(_element, _root);
        Update(restart: true);
    }

    private void OnPositioned(object? sender, EventArgs e) => Update(restart: true);
    private void OnFullscreenChanged(object? sender, bool full) => Update(restart: false);

    public void Dispose()
    {
        _disposed = true;
        _bar.Positioned -= OnPositioned;
        _bar.FullscreenChanged -= OnFullscreenChanged;
        SetViewport(null);
        DeviceReplaced -= OnDeviceReplaced;
        SetActive(false);
        if (_outerHost.Parent is Grid layout) layout.Children.Remove(_outerHost);
    }

    public void SetActive(bool active) { _active = active; Update(restart: false); }

    /// <summary>Cores e intensidades do tema atual (no claro, mais vivas e com a borda mais marcada).</summary>
    public void UpdateColors()
    {
        bool dark = App.IsDarkTheme;
        var palette = Palette(dark);
        foreach (var brush in new[] { _lineBrush, _glowBrush, _outerBrush })
            for (int i = 0; i < brush.ColorStops.Count; i++) brush.ColorStops[i].Color = palette[i % palette.Length];
        _lineRoot.Opacity = LineOpacity(dark);
        _glowRoot.Opacity = GlowOpacity(dark);
        _outerRoot.Opacity = GlowRim.Opacity(HaloBackground, 1f);
        _glowOpacity = GlowOpacity(dark);
    }

    private void SetViewport(ScrollViewer? viewport)
    {
        if (_viewport == viewport) return;
        if (_viewport is not null) _viewport.ViewChanged -= OnScrolled;
        _viewport = viewport;
        if (_viewport is not null) _viewport.ViewChanged += OnScrolled;
    }

    private void OnScrolled(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_running) Place();
    }

    private void Place()
    {
        if (!_masksReady || _disposed) return;
        try
        {
            // O módulo pode trocar de lado. Localize o viewport atual, não o da criação da barra.
            DependencyObject? parent = _element;
            while (parent is not null && parent is not ScrollViewer && parent != _outerHost.Parent)
                parent = VisualTreeHelper.GetParent(parent);
            SetViewport(parent as ScrollViewer);
            if (parent is not FrameworkElement bounds) { _outerRoot.IsVisible = false; return; }
            var p = _element.TransformToVisual(_outerHost).TransformPoint(new Windows.Foundation.Point(0, 0));
            var origin = bounds.TransformToVisual(_outerHost).TransformPoint(new Windows.Foundation.Point(0, 0));
            if (GlowRim.Clip(p.X, p.Y, _size.X, _size.Y, origin.X, origin.Y,
                origin.X + bounds.ActualWidth, origin.Y + bounds.ActualHeight) is not { } clip)
            {
                _outerRoot.IsVisible = false;
                return;
            }
            if (_clip.LeftInset != clip.Left) _clip.LeftInset = clip.Left;
            if (_clip.TopInset != clip.Top) _clip.TopInset = clip.Top;
            if (_clip.RightInset != clip.Right) _clip.RightInset = clip.Right;
            if (_clip.BottomInset != clip.Bottom) _clip.BottomInset = clip.Bottom;
            var offset = new Vector3((float)p.X - OuterPad, (float)p.Y - OuterPad, 0);
            if (!_outerRoot.IsVisible) _outerRoot.IsVisible = true;
            if (offset != _placed) { _outerRoot.Offset = offset; _placed = offset; }
        }
        catch (ArgumentException) { _outerRoot.IsVisible = false; } // reorganização dos módulos
    }

    // O contorno, o brilho e o halo compartilham a mesma amostra de tempo da tela da barra.
    private readonly record struct SlideSpec(CompositionLinearGradientBrush Brush, float Distance, double Seconds);
    private readonly List<SlideSpec> _slides = [];
    public Color? HaloBackground { get; set; }
    private float _glowOpacity;
    private Action<double>? _frame;

    /// <summary>Desliza o gradiente um período inteiro por ciclo (emenda perfeita), em velocidade constante.</summary>
    private void Slide(CompositionLinearGradientBrush brush, float originX, float period, float direction, float pace)
    {
        brush.StartPoint = new Vector2(originX, 0);
        brush.EndPoint = new Vector2(originX + period, 0);
        _slides.Add(new(brush, direction * period, period / (PixelsPerSecond * pace)));
    }

    /// <summary>Respiração lenta da intensidade (100% → 70% → 112% → 100%), num ritmo que não coincide com o das cores.</summary>
    internal static float Breath(double t, double seconds, float opacity)
    {
        double p = FrameClock.Phase(t, seconds);
        double k = p < 0.38 ? 1 + (0.7 - 1) * (p / 0.38) : p < 0.71 ? 0.7 + (1.12 - 0.7) * ((p - 0.38) / 0.33) : 1.12 + (1 - 1.12) * ((p - 0.71) / 0.29);
        return (float)(opacity * k);
    }

    private void OnFrame(double t)
    {
        if (!_running || _disposed) return;
        if (!_masksReady && _retry.Ready(Environment.TickCount64))
        {
            DrawMasks(_size);
            Place();
        }
        foreach (var slide in _slides) slide.Brush.Offset = new Vector2((float)(slide.Distance * FrameClock.Phase(t, slide.Seconds)), 0);
        _glowRoot.Opacity = Breath(t, 7.3, _glowOpacity);
        _outerRoot.Opacity = GlowRim.Opacity(HaloBackground, Breath(t, 9.1, 1f));
    }

    private void Update(bool restart)
    {
        var size = new Vector2((float)_element.ActualWidth, (float)_element.ActualHeight);
        bool on = !_disposed && _active && Enabled && AnimationGate.Allowed && !_bar.AnimationsCovered
            && _attached && _element.IsLoaded && _element.Visibility == Visibility.Visible && size.X > 20 && size.Y > 10;
        if (!on)
        {
            if (_running)
            {
                if (_frame is not null) FrameClock.Remove(_frame);
                foreach (var brush in new[] { _lineBrush, _glowBrush, _outerBrush }) brush.Offset = Vector2.Zero;
                _glowRoot.Opacity = GlowOpacity(App.IsDarkTheme); _outerRoot.Opacity = GlowRim.Opacity(HaloBackground, 1f);
                _running = false;
            }
            _root.IsVisible = false;
            _outerRoot.IsVisible = false;
            return;
        }
        if (_running && !restart && size == _size && _maskScale == (float)(_element.XamlRoot?.RasterizationScale ?? 1.0)) return;
        if (size != _size || (!_running && !_masksReady)) InvalidateMasks();
        _size = size;
        float corner = Math.Min(_corner, (size.Y - 1) / 2);
        // O visual filho de um elemento não herda o tamanho dele: tamanhos explícitos.
        _root.Size = size; _glowRoot.Size = size; _lineRoot.Size = size;
        _geometry.Offset = new Vector2(0.5f);
        _geometry.Size = size - new Vector2(1f);
        _geometry.CornerRadius = new Vector2(corner);
        _outerRoot.Size = size + new Vector2(2 * OuterPad);
        DrawMasks(size);
        // Um ciclo de cores ocupa o dobro da largura (como o background-size 200% do original): poucas cores por vez.
        float period = Math.Max(240f, size.X * 2);
        _slides.Clear();
        Slide(_lineBrush, 0, period, 1, 1.00f);
        Slide(_glowBrush, 0, period * 1.37f, -1, 0.91f);     // sentido oposto ao da linha
        Slide(_outerBrush, OuterPad, period, 1, 1.00f); // mesma cor da linha em cada ponto
        _glowOpacity = GlowOpacity(App.IsDarkTheme);
        Place();
        _root.IsVisible = true;
        _running = true;
        FrameClock.Add(_element, _frame ??= OnFrame);
    }
}

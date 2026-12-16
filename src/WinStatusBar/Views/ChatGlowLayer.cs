using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using WinStatusBar.Services;

namespace WinStatusBar.Views;

/// <summary>
/// Camada de composição atrás dos controles. As sombras dos cartões são recortadas por fora para
/// preservar a transparência interna. Apenas os botões principais têm elevação em repouso.
/// </summary>
internal sealed class ChatGlowLayer
{
    public enum Kind { Quiet, Accent, Toggle, Card, Capsule }

    private sealed class Item
    {
        public required FrameworkElement Target;
        public required Kind Kind;
        public required SpriteVisual Sprite;
        public required DropShadow Shadow;
        public required ShapeVisual Mask;
        public required CompositionRoundedRectangleGeometry Geometry;
        public required CompositionVisualSurface Surface;
        public bool Hover;
        public Vector2 Size;
        public Vector3 Offset;
        public float Radius;
    }

    private readonly FrameworkElement _layer;
    private readonly Compositor _compositor;
    private readonly ContainerVisual _root;
    private readonly List<Item> _items = [];
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _hoverWatch;

    public ChatGlowLayer(Panel host)
    {
        _layer = new Border { IsHitTestVisible = false };
        if (host is Grid grid)
        {
            Grid.SetColumnSpan(_layer, Math.Max(1, grid.ColumnDefinitions.Count));
            Grid.SetRowSpan(_layer, Math.Max(1, grid.RowDefinitions.Count));
        }
        host.Children.Insert(0, _layer);
        _compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        _root = _compositor.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(_layer, _root);
        // Posições e tamanhos acompanham o layout (pílulas que mudam de largura, botão que aparece ou some).
        host.LayoutUpdated += (_, _) => Sync();
    }

    private static bool IsCard(Kind kind) => kind is Kind.Card or Kind.Capsule;

    public void Add(FrameworkElement target, Kind kind)
    {
        var geometry = _compositor.CreateRoundedRectangleGeometry();
        var shape = _compositor.CreateSpriteShape(geometry);
        shape.FillBrush = _compositor.CreateColorBrush(Microsoft.UI.Colors.White);
        var mask = _compositor.CreateShapeVisual();
        mask.Shapes.Add(shape);
        var surface = _compositor.CreateVisualSurface();
        surface.SourceVisual = mask;
        var maskBrush = _compositor.CreateSurfaceBrush(surface);
        maskBrush.Stretch = CompositionStretch.Fill;
        // Uma sombra por item. Nos cartões ela é recortada pelo contorno arredondado (ver Sync), assim só aparece por
        // fora, inclusive nos cantos. As quatro faixas retas de antes deixavam os cantos sem sombra.
        var shadow = _compositor.CreateDropShadow();
        shadow.Mask = maskBrush;
        var sprite = _compositor.CreateSpriteVisual();
        sprite.Brush = _compositor.CreateColorBrush(Microsoft.UI.Colors.Transparent);
        sprite.Shadow = shadow;
        _root.Children.InsertAtBottom(sprite);
        var item = new Item
        {
            Target = target, Kind = kind, Sprite = sprite, Shadow = shadow,
            Mask = mask, Geometry = geometry, Surface = surface
        };
        _items.Add(item);

        if (!IsCard(kind))
        {
            target.PointerEntered += (_, _) => SetHover(item, true);
            target.PointerExited += (_, _) => SetHover(item, false);
            target.PointerCaptureLost += (_, _) => SetHover(item, false);
            target.PointerCanceled += (_, _) => SetHover(item, false);
            if (target is Control control) control.IsEnabledChanged += (_, _) =>
            {
                if (!control.IsEnabled) { item.Hover = false; ChatFluentSkin.ResetScale(target); }
                Apply(item, animate: true);
            };
            if (target is ButtonBase button)
                button.RegisterPropertyChangedCallback(ButtonBase.IsPressedProperty, (_, _) => Apply(item, animate: true));
            if (target is ToggleButton toggle)
                toggle.RegisterPropertyChangedCallback(ToggleButton.IsCheckedProperty, (_, _) => Apply(item, animate: true));
        }
        Apply(item, animate: false);
    }

    /// <summary>Tema, cor de destaque ou Alto Contraste mudaram: reaplica as cores sem animar.</summary>
    public void Refresh()
    {
        foreach (var item in _items) Apply(item, animate: false);
    }

    /// <summary>Desliga qualquer brilho (janela ocultada, menu aberto por cima).</summary>
    public void ClearHover()
    {
        foreach (var item in _items)
        {
            if (IsCard(item.Kind)) continue;
            ChatFluentSkin.ResetScale(item.Target);
            if (item.Hover) { item.Hover = false; Apply(item, animate: false); }
        }
        _hoverWatch?.Stop();
    }

    private void SetHover(Item item, bool hover)
    {
        if (item.Hover == hover) return;
        item.Hover = hover;
        Apply(item, animate: true);
        if (hover) WatchHover();
    }

    /// <summary>
    /// Um menu aberto por cima do botão é outra janela: o WinUI não avisa que o mouse saiu e o brilho ficava preso.
    /// Enquanto houver brilho, confere a cada 150 ms se o cursor ainda está sobre o botão (e sobre esta janela).
    /// </summary>
    private void WatchHover()
    {
        if (_hoverWatch is null)
        {
            _hoverWatch = _layer.DispatcherQueue.CreateTimer();
            _hoverWatch.Interval = TimeSpan.FromMilliseconds(150);
            _hoverWatch.IsRepeating = true;
            _hoverWatch.Tick += (_, _) =>
            {
                bool any = false;
                foreach (var item in _items)
                {
                    if (!item.Hover) continue;
                    if (PointerIsOver(item.Target)) { any = true; continue; }
                    ChatFluentSkin.ResetScale(item.Target);
                    item.Hover = false; Apply(item, animate: true);
                }
                if (!any) _hoverWatch.Stop();
            };
        }
        _hoverWatch.Start();
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    private static bool PointerIsOver(FrameworkElement target)
    {
        try
        {
            if (target.XamlRoot is not { } root || target.Visibility != Visibility.Visible) return false;
            var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(root.ContentIslandEnvironment.AppWindowId);
            if (!GetCursorPos(out var screen)) return true;
            var under = WindowFromPoint(screen);
            if (under != hwnd && GetAncestor(under, 2 /* GA_ROOT */) != hwnd) return false; // um menu (outra janela) está por cima
            var client = screen;
            ScreenToClient(hwnd, ref client);
            double scale = root.RasterizationScale;
            var origin = target.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            double x = client.X / scale, y = client.Y / scale;
            return x >= origin.X && y >= origin.Y && x <= origin.X + target.ActualWidth && y <= origin.Y + target.ActualHeight;
        }
        catch { return false; }
    }

    private static Color Accent =>
        ThemeBrushes.Get("AccentFillColorDefaultBrush") is SolidColorBrush brush ? brush.Color : Microsoft.UI.Colors.Transparent;

    private void Sync()
    {
        foreach (var item in _items)
        {
            var target = item.Target;
            bool shown = target.Visibility == Visibility.Visible && target.ActualWidth >= 1 && target.ActualHeight >= 1;
            item.Sprite.IsVisible = shown;
            if (!shown) continue;
            var origin = target.TransformToVisual(_layer).TransformPoint(new Windows.Foundation.Point(0, 0));
            var size = new Vector2((float)target.ActualWidth, (float)target.ActualHeight);
            var offset = new Vector3((float)origin.X, (float)origin.Y, 0);
            if (offset != item.Offset)
            {
                item.Offset = offset;
                item.Sprite.Offset = offset;
            }
            // Durante a resposta o campo muda de posição várias vezes. Só refaz a geometria se mudar de forma.
            float radius = Math.Min(CornerOf(target), Math.Min(size.X, size.Y) / 2f);
            if (size == item.Size && radius == item.Radius) continue;
            item.Size = size;
            item.Radius = radius;
            item.Geometry.Size = size;
            item.Geometry.CornerRadius = new Vector2(radius, radius);
            item.Mask.Size = size;
            item.Surface.SourceSize = size;
            item.Sprite.Size = size;
            if (IsCard(item.Kind)) item.Sprite.Clip = OutsideClip(size, radius);
        }
    }

    /// <summary>
    /// Recorte "só por fora": uma área 40 px maior que o cartão menos o próprio cartão com os cantos arredondados.
    /// A sombra nunca escurece o interior translúcido e acompanha a curva dos cantos.
    /// </summary>
    private CompositionGeometricClip OutsideClip(Vector2 size, float radius)
    {
        const float margin = 40f;
        var device = Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice();
        using var outer = Microsoft.Graphics.Canvas.Geometry.CanvasGeometry.CreateRectangle(device,
            -margin, -margin, size.X + margin * 2, size.Y + margin * 2);
        using var inner = Microsoft.Graphics.Canvas.Geometry.CanvasGeometry.CreateRoundedRectangle(device,
            0, 0, size.X, size.Y, radius, radius);
        var ring = outer.CombineWith(inner, Matrix3x2.Identity, Microsoft.Graphics.Canvas.Geometry.CanvasGeometryCombine.Exclude);
        var path = _compositor.CreatePathGeometry(new CompositionPath(ring));
        return _compositor.CreateGeometricClip(path);
    }

    private static float CornerOf(FrameworkElement element) => element switch
    {
        Control c => (float)c.CornerRadius.TopLeft,
        Border b => (float)b.CornerRadius.TopLeft,
        _ => 8f,
    };

    private void Apply(Item item, bool animate)
    {
        var shadow = item.Shadow;
        bool dark = App.IsDarkTheme;
        bool highContrast = ChatFluentSkin.IsHighContrast;
        bool enabled = item.Target is not Control c || c.IsEnabled;
        bool on = item.Target is ToggleButton { IsChecked: true };
        bool pressed = item.Target is ButtonBase { IsPressed: true };

        // A cor vem do tema. No alto contraste o Windows assume todos os indicadores de estado.
        shadow.Color = IsCard(item.Kind) ? Microsoft.UI.Colors.Black : Accent;
        (float opacity, float blur, float depth) = item.Kind switch
        {
            Kind.Card => (dark ? .50f : .18f, 15f, 4f),
            Kind.Capsule => (dark ? .32f : .12f, 8f, 2f),
            Kind.Accent when pressed => (.09f, 4f, 1f),
            Kind.Accent when item.Hover => (dark ? .36f : .29f, 11f, 3f),
            Kind.Accent => (dark ? .22f : .17f, 7f, 2f),
            Kind.Toggle when on && item.Hover && !pressed => (.10f, 9f, 1f),
            _ when item.Hover && !pressed => (.065f, 8f, 0f),
            _ => (0f, 5f, 0f),
        };
        if (highContrast || !enabled) opacity = 0;
        var offset = new Vector3(0, depth, 0);
        if (!animate || !ChatFluentSkin.UseAnimations)
        {
            shadow.StopAnimation("Opacity");
            shadow.StopAnimation("BlurRadius");
            shadow.StopAnimation("Offset");
            shadow.Opacity = opacity;
            shadow.BlurRadius = blur;
            shadow.Offset = offset;
            return;
        }

        var duration = TimeSpan.FromMilliseconds(pressed ? 80 : item.Hover ? 145 : 190);
        var ease = _compositor.CreateCubicBezierEasingFunction(new(.2f, .72f), new(.32f, 1));
        void Animate(string property, float value)
        {
            var a = _compositor.CreateScalarKeyFrameAnimation();
            a.StopBehavior = AnimationStopBehavior.LeaveCurrentValue;
            a.InsertKeyFrame(1f, value, ease);
            a.Duration = duration;
            shadow.StartAnimation(property, a);
        }
        Animate("Opacity", opacity);
        Animate("BlurRadius", blur);
        var movement = _compositor.CreateVector3KeyFrameAnimation();
        movement.StopBehavior = AnimationStopBehavior.LeaveCurrentValue;
        movement.InsertKeyFrame(1f, offset, ease);
        movement.Duration = duration;
        shadow.StartAnimation("Offset", movement);
    }
}

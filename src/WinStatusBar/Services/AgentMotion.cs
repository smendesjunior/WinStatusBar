using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace WinStatusBar.Services;

/// <summary>
/// Movimento do símbolo na pílula e no menu, sem alterar o espaço que ele ocupa no layout.
/// Codex, Claude e Ollama usam seus próprios controles.
/// </summary>
public static class AgentMotion
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
        "Kind", typeof(string), typeof(AgentMotion), new PropertyMetadata("", (d, _) => Hook(d)));
    public static readonly DependencyProperty ActiveProperty = DependencyProperty.RegisterAttached(
        "Active", typeof(bool), typeof(AgentMotion), new PropertyMetadata(false, (d, _) => Hook(d)));
    private static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached(
        "Hooked", typeof(bool), typeof(AgentMotion), new PropertyMetadata(false));
    private static readonly DependencyProperty FrameProperty = DependencyProperty.RegisterAttached(
        "Frame", typeof(Action<double>), typeof(AgentMotion), new PropertyMetadata(null));

    public static string GetKind(DependencyObject d) => (string)d.GetValue(KindProperty);
    public static void SetKind(DependencyObject d, string value) => d.SetValue(KindProperty, value);
    public static bool GetActive(DependencyObject d) => (bool)d.GetValue(ActiveProperty);
    public static void SetActive(DependencyObject d, bool value) => d.SetValue(ActiveProperty, value);

    public static string KindFor(string key) => AgentMotionProfile.KindFor(key);

    private static void Hook(DependencyObject d)
    {
        if (d is not FrameworkElement fe) return;
        if (!(bool)fe.GetValue(HookedProperty))
        {
            fe.SetValue(HookedProperty, true);
            fe.Loaded += (_, _) => Apply(fe);
            fe.SizeChanged += (_, _) => Apply(fe);
            fe.Unloaded += (_, _) => Stop(fe);
            Views.AnimationGate.Watch(fe, () => Apply(fe));
        }
        Apply(fe);
    }

    private static void Stop(FrameworkElement fe)
    {
        if (fe.GetValue(FrameProperty) is not Action<double> frame) return;
        Views.FrameClock.Remove(frame);
        fe.ClearValue(FrameProperty);
        ElementCompositionPreview.SetElementChildVisual(fe, null);
        var visual = ElementCompositionPreview.GetElementVisual(fe);
        visual.TransformMatrix = Matrix4x4.Identity;
        visual.Opacity = 1;
    }

    private static void Apply(FrameworkElement fe)
    {
        Stop(fe);
        if (!GetActive(fe) || !fe.IsLoaded || fe.ActualWidth <= 0 || fe.ActualHeight <= 0 || !Views.AnimationGate.Allowed) return;
        var visual = ElementCompositionPreview.GetElementVisual(fe);
        string kind = GetKind(fe);
        var size = new Vector2((float)fe.ActualWidth, (float)fe.ActualHeight);
        float baseline = kind == "mountain" ? IconService.AntigravityBaseline : .5f;
        var accent = CreateAccent(fe, kind, size, visual.Compositor);
        double start = Views.FrameClock.Now, cycle = AgentMotionProfile.Seconds(kind);
        Action<double> frame = t =>
        {
            var pose = AgentMotionProfile.Sample(kind, (float)Views.FrameClock.Phase(t - start, cycle));
            if (kind != "vortex") visual.TransformMatrix = AgentMotionProfile.Transform(pose, size, baseline);
            if (kind == "breathe") visual.Opacity = pose.Opacity;
            accent?.Invoke(pose);
        };
        fe.SetValue(FrameProperty, frame);
        Views.FrameClock.Add(fe, frame);
    }

    private static Action<AgentMotionProfile.Pose>? CreateAccent(FrameworkElement host, string kind, Vector2 size, Compositor compositor)
    {
        if (kind is not ("gather" or "vortex" or "orbit") || host is not Grid grid || grid.Children.OfType<Image>().FirstOrDefault() is not { } icon)
            return null;
        try
        {
            var layer = compositor.CreateContainerVisual();
            layer.Size = size;
            Action<AgentMotionProfile.Pose> update;
            if (kind == "orbit") update = CreateAtom(layer);
            else if (kind == "vortex") update = CreateVortex(layer);
            else
            {
                // A máscara acompanha o carregamento do SVG sem redesenhar o arquivo por quadro.
                var surface = compositor.CreateVisualSurface();
                surface.SourceVisual = ElementCompositionPreview.GetElementVisual(icon);
                surface.SourceSize = size;
                var mask = compositor.CreateSurfaceBrush(surface);
                update = CreateBands(layer, mask);
            }
            ElementCompositionPreview.SetElementChildVisual(host, layer);
            return update;
        }
        catch (Exception ex)
        {
            App.Log("Reflexo do ícone indisponível: " + ex.Message);
            return null;
        }
    }

    private static SpriteVisual AddSprite(ContainerVisual layer, CompositionBrush brush, float fraction = 1, CompositionBrush? mask = null)
    {
        var sprite = layer.Compositor.CreateSpriteVisual();
        sprite.Size = layer.Size * fraction;
        sprite.Offset = new Vector3((layer.Size - sprite.Size) / 2, 0);
        if (mask is not null)
        {
            var masked = layer.Compositor.CreateMaskBrush();
            masked.Mask = mask;
            masked.Source = brush;
            brush = masked;
        }
        sprite.Brush = brush;
        layer.Children.InsertAtTop(sprite);
        return sprite;
    }

    private static Action<AgentMotionProfile.Pose> CreateBands(ContainerVisual layer, CompositionBrush mask)
    {
        CompositionLinearGradientBrush Band()
        {
            var compositor = layer.Compositor;
            var brush = compositor.CreateLinearGradientBrush();
            brush.ColorStops.Add(compositor.CreateColorGradientStop(0, Colors.Transparent));
            brush.ColorStops.Add(compositor.CreateColorGradientStop(.5f, Colors.White));
            brush.ColorStops.Add(compositor.CreateColorGradientStop(1, Colors.Transparent));
            AddSprite(layer, brush, mask: mask);
            return brush;
        }
        var first = Band();
        var second = Band();
        var direction = new Vector2(1, .45f);
        var radius = direction * .2f;
        return pose =>
        {
            layer.Opacity = pose.Light * .84f;
            if (pose.Light <= 0) return;
            var point = new Vector2(.5f) + direction * (pose.Position - .5f);
            first.StartPoint = point - radius;
            first.EndPoint = point + radius;
            second.StartPoint = Vector2.One - point - radius;
            second.EndPoint = Vector2.One - point + radius;
        };
    }

    private static CompositionRadialGradientBrush Radial(Compositor compositor, params (float At, Color Color)[] stops)
    {
        var brush = compositor.CreateRadialGradientBrush();
        foreach (var (at, color) in stops)
            brush.ColorStops.Add(compositor.CreateColorGradientStop(at, color));
        return brush;
    }

    private static Action<AgentMotionProfile.Pose> CreateVortex(ContainerVisual layer)
    {
        // A marca e o disco escuro ficam parados. O anel e seu brilho compartilham o mesmo eixo.
        var c = layer.Compositor;
        var size = layer.Size;
        var horizon = c.CreateContainerVisual();
        horizon.Size = size;
        horizon.CenterPoint = new Vector3(size / 2, 0);
        layer.Children.InsertAtTop(horizon);
        var geometry = c.CreateEllipseGeometry();
        geometry.Center = size / 2;
        geometry.Radius = size * .21f;
        var gradient = c.CreateLinearGradientBrush();
        gradient.StartPoint = new Vector2(0, .5f);
        gradient.EndPoint = new Vector2(1, .5f);
        gradient.ColorStops.Add(c.CreateColorGradientStop(0, Colors.MidnightBlue));
        gradient.ColorStops.Add(c.CreateColorGradientStop(.54f, Colors.SlateGray));
        gradient.ColorStops.Add(c.CreateColorGradientStop(.85f, Colors.LightSkyBlue));
        gradient.ColorStops.Add(c.CreateColorGradientStop(1, Colors.White));
        var ring = c.CreateSpriteShape(geometry);
        ring.StrokeThickness = size.X * .067f;
        ring.StrokeBrush = gradient;
        var trace = c.CreateShapeVisual();
        trace.Size = size;
        trace.Shapes.Add(ring);
        horizon.Children.InsertAtTop(trace);
        var flare = Radial(c, (0, Colors.White), (.22f, Colors.AliceBlue), (1, Color.FromArgb(0, 70, 157, 255)));
        var spot = AddSprite(horizon, flare, .32f);
        spot.Offset += new Vector3(size.X * .21f, 0, 0);
        var core = Radial(c, (0, Colors.Black), (.82f, Colors.Black), (1, Colors.Transparent));
        AddSprite(layer, core, .42f);
        return pose => horizon.RotationAngleInDegrees = 360 * pose.Position;
    }

    private static Action<AgentMotionProfile.Pose> CreateAtom(ContainerVisual layer)
    {
        SpriteVisual Particle(Color color, float diameter) =>
            AddSprite(layer, Radial(layer.Compositor, (0, Colors.White), (.46f, color), (1, Colors.Transparent)), diameter);
        Particle(Colors.MediumPurple, .23f);
        SpriteVisual[] electrons = [Particle(Colors.DeepSkyBlue, .24f), Particle(Colors.HotPink, .24f), Particle(Colors.OrangeRed, .24f)];
        var size = layer.Size;
        return pose =>
        {
            for (int i = 0; i < electrons.Length; i++)
            {
                var (x, y, depth) = AgentMotionProfile.Electron(i, pose.Position);
                var electron = electrons[i];
                electron.Size = size * (.22f + .035f * depth);
                electron.Offset = new Vector3((size - electron.Size) / 2 + size * new Vector2(x, y), 0);
                electron.Opacity = .84f + .16f * depth;
            }
        };
    }
}

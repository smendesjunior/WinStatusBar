using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using WinStatusBar.Views;

namespace WinStatusBar.Clip;

/// <summary>O compositor anima só a superfície da barra e os cartões que já estão na tela.</summary>
internal static class ClipMotion
{
    public static void Slide(UIElement element, float x, float y, int ms, bool fade = false, Action? onHidden = null, bool resume = false)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        bool closing = onHidden is not null;
        if (!AnimationGate.Allowed)
        {
            visual.StopAnimation("Translation");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            visual.Opacity = 1;
            onHidden?.Invoke();
            return;
        }

        var compositor = visual.Compositor;
        var batch = closing ? compositor.CreateScopedBatch(CompositionBatchTypes.Animation) : null;
        var slide = compositor.CreateVector3KeyFrameAnimation();
        var distance = new Vector3(x, y, 0);
        var easing = closing
            ? compositor.CreateCubicBezierEasingFunction(new(.4f, 0), new(.9f, .6f))
            : compositor.CreateCubicBezierEasingFunction(new(.15f, .82f), new(.28f, 1));
        // Uma inversão rápida começa onde o compositor está, sem saltar para uma extremidade.
        slide.StopBehavior = AnimationStopBehavior.LeaveCurrentValue;
        if (closing || resume) slide.InsertExpressionKeyFrame(0, "this.StartingValue");
        else slide.InsertKeyFrame(0, distance);
        slide.InsertKeyFrame(1, closing ? distance : Vector3.Zero, easing);
        slide.Duration = TimeSpan.FromMilliseconds(ms);
        visual.StartAnimation("Translation", slide);
        if (fade)
        {
            var alpha = compositor.CreateScalarKeyFrameAnimation();
            alpha.InsertKeyFrame(0, 0);
            alpha.InsertKeyFrame(1, 1);
            alpha.Duration = TimeSpan.FromMilliseconds(ms * .8);
            visual.StartAnimation("Opacity", alpha);
        }
        if (batch is not null)
        {
            batch.Completed += (_, _) => onHidden!();
            batch.End();
        }
    }

    public static void MoveFilter(FrameworkElement pill, float dx, float widthRatio)
    {
        if (!AnimationGate.Allowed) return;
        Slide(pill, dx, 0, 215);
        var face = ElementCompositionPreview.GetElementVisual(pill);
        var scale = face.Compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0, new Vector3(widthRatio, 1, 1));
        scale.InsertKeyFrame(1, Vector3.One, face.Compositor.CreateCubicBezierEasingFunction(new(.15f, .82f), new(.28f, 1)));
        scale.Duration = TimeSpan.FromMilliseconds(215);
        face.StartAnimation("Scale", scale);
    }

    public static void Appear(FrameworkElement card)
    {
        if (!AnimationGate.Allowed) return;
        Slide(card, 0, 10, 215, true);
        var face = ElementCompositionPreview.GetElementVisual(card);
        face.CenterPoint = new Vector3(card.ActualSize * .5f, 0);
        var scale = face.Compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0, new Vector3(.88f, .88f, 1));
        scale.InsertKeyFrame(1, Vector3.One, face.Compositor.CreateCubicBezierEasingFunction(new(.16f, .8f), new(.24f, 1)));
        scale.Duration = TimeSpan.FromMilliseconds(230);
        face.StartAnimation("Scale", scale);
    }

    public static void Hover(FrameworkElement card, UIElement tools, bool show, bool pressed = false, bool reset = false)
    {
        var face = ElementCompositionPreview.GetElementVisual(card);
        bool animate = !reset && AnimationGate.Allowed;
        if (!animate)
        {
            tools.OpacityTransition = null;
            tools.TranslationTransition = null;
        }
        else
        {
            tools.OpacityTransition ??= new ScalarTransition { Duration = TimeSpan.FromMilliseconds(125) };
            tools.TranslationTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(165) };
        }
        tools.Translation = show ? Vector3.Zero : new Vector3(0, -6, 0);
        tools.IsHitTestVisible = show;
        tools.Opacity = show ? 1 : 0;
        float factor = pressed ? .98f : show ? 1.045f : 1;
        var target = new Vector3(factor, factor, 1);
        if (!animate)
        {
            face.StopAnimation("Scale");
            face.Scale = target;
            return;
        }
        face.CenterPoint = new Vector3(card.ActualSize * .5f, 0);
        var scale = face.Compositor.CreateVector3KeyFrameAnimation();
        scale.StopBehavior = AnimationStopBehavior.LeaveCurrentValue;
        scale.InsertKeyFrame(1, target, face.Compositor.CreateCubicBezierEasingFunction(new(.2f, .72f), new(.32f, 1)));
        scale.Duration = TimeSpan.FromMilliseconds(pressed ? 75 : 155);
        face.StartAnimation("Scale", scale);
    }
}

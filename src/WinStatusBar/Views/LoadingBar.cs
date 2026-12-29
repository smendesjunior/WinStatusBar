using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinStatusBar.Views;

/// <summary>As duas faixas do indicador indeterminado usam a curva e a duração do próprio tema WinUI.</summary>
internal static class LoadingBar
{
    public static ProgressBar Create()
    {
        var bar = new ProgressBar { IsIndeterminate = true, Height = 3, MinHeight = 3, CornerRadius = new CornerRadius(1.5) };
        Storyboard? motion = null;

        // O modelo de ProgressBar do WinUI 1.8 repete as duas faixas a cada 2 s.
        void Draw(double now) => motion?.Seek(TimeSpan.FromSeconds(now % 2));

        void Sync()
        {
            if (motion is null) return;
            motion.Pause();
            if (bar.IsLoaded && bar.Visibility == Visibility.Visible && AnimationGate.Allowed)
                FrameClock.Add(bar, Draw);
            else
            {
                FrameClock.Remove(Draw);
                Draw(.75);
            }
        }

        void BindMotion()
        {
            // Um tema sem este estado mantém sua animação nativa.
            if (!bar.IsLoaded || VisualTreeHelper.GetChildrenCount(bar) == 0 ||
                VisualTreeHelper.GetChild(bar, 0) is not FrameworkElement root) return;
            var current = VisualStateManager.GetVisualStateGroups(root)
                .Select(group => group.CurrentState).FirstOrDefault(state => state?.Name == "Indeterminate")?.Storyboard;
            if (current is null) return;
            motion = current;
            Sync();
        }
        bar.Loaded += (_, _) => BindMotion();
        // Ao mudar de tamanho ou escala o WinUI pode reiniciar o storyboard do modelo.
        bar.SizeChanged += (_, _) => BindMotion();
        bar.Unloaded += (_, _) => { FrameClock.Remove(Draw); motion = null; };
        bar.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => Sync());
        AnimationGate.Watch(bar, Sync);
        return bar;
    }
}

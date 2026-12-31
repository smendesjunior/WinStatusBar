using Microsoft.UI.Xaml;

namespace WinStatusBar.Views;

/// <summary>
/// Animações da barra (estrela do Claude, logotipos girando, brilho do contorno, círculo da tarefa) só quando alguém pode
/// vê-las: animações do Windows ligadas, tela da sessão acesa e sessão desbloqueada (<see cref="Core.Presence"/>).
/// Com a tela apagada, as animações em XAML continuavam acordando a thread da interface ~200 vezes por segundo
/// (medido em 10/11/2026), sem nada para desenhar.
/// </summary>
internal static class AnimationGate
{
    private static readonly Windows.UI.ViewManagement.UISettings Ui = new();
    private static event Action? EffectsChanged;

    static AnimationGate()
    {
        Ui.AnimationsEnabledChanged += (_, _) => EffectsChanged?.Invoke();
    }

    public static bool Allowed
    {
        get
        {
            if (Core.Presence.Away) return false;
            try { return Ui.AnimationsEnabled; } catch { return true; }
        }
    }

    /// <summary>Observa a presença e a opção de animações do Windows apenas enquanto o controle estiver carregado.</summary>
    public static void Watch(FrameworkElement element, Action sync)
    {
        var queue = element.DispatcherQueue;
        bool subscribed = false;
        void Notify() => queue.TryEnqueue(() => { if (subscribed) sync(); });
        void OnChanged(bool _) => Notify();
        void Subscribe()
        {
            if (subscribed) return;
            subscribed = true;
            Core.Presence.Changed += OnChanged;
            EffectsChanged += Notify;
            sync(); // o controle pode ter sido recarregado sem mudar de tamanho ou estado
        }
        if (element.IsLoaded) Subscribe();
        element.Loaded += (_, _) => Subscribe();
        element.Unloaded += (_, _) =>
        {
            subscribed = false;
            Core.Presence.Changed -= OnChanged;
            EffectsChanged -= Notify;
        };
    }
}

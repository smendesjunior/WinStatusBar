using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using WinStatusBar.Core.Settings;
using WinStatusBar.Services;
using WinStatusBar.Interop;
using static WinStatusBar.Interop.Win32;

namespace WinStatusBar.Views;

/// <summary>
/// Fundo "Adaptativo": a barra parece uma extensão da barra de título da janela abaixo dela.
/// Camadas: (1) a base — o mesmo material do Windows (Mica, Mica Alt, Acrílico), que segue o estado ativo/inativo da
/// janela, ou transparente; (2) por cima, a cor sólida ou o degradê da barra de título, com transição suave.
/// A base só é trocada com a camada de cima cobrindo a barra: nunca aparece um quadro sem fundo.
/// Velocidade: leitura fora da thread da interface; memória por janela aplicada na hora ao trocar de janela;
/// eventos de outros monitores ignorados; ao arrastar, no máximo uma leitura a cada 100 ms.
/// </summary>
public sealed partial class BarWindow
{
    private DispatcherQueueTimer? _adaptivePoll, _adaptiveSoon, _adaptiveBurst, _adaptiveReveal;
    private readonly AdaptiveCycle _adaptiveCycle = new();
    private readonly MaterialRetry _materialRetry = new();
    private AdaptiveBurst _burst = new();
    private long _lastCapture;
    private WindowOwner _adaptiveOwner;
    private bool _wallpaperHooked;
    private TintBackdrop? _tint;
    private AdaptiveState? _adaptiveState;
    private IntPtr _adaptiveTarget;
    private bool _adaptiveActive;
    private AdaptiveState? _pendingMode;
    private IntPtr _pendingTarget;
    private bool _adaptiveHooked;
    private int _stableSamples, _foregroundGeneration;
    private string? _lastLogged;
    private Brush? _pendingOverlay;
    private BrushTransition? _overlayTransition;
    /// <summary>Última aparência de cada janela, ativa e inativa: aplicada na hora quando ela volta para a frente.</summary>
    private readonly AdaptiveCache<AdaptiveSample> _lookCache = new();
    /// <summary>Monitor desta barra na última leitura: os eventos de janela (dezenas por segundo ao arrastar) conferem
    /// por ele, sem enumerar os monitores a cada evento. Renovado a cada leitura (1 a 3 s).</summary>
    private MonitorInfo? _lastMonitor;
    private static readonly uint SelfPid = (uint)Environment.ProcessId;

    private void StartAdaptive()
    {
        _adaptiveCycle.Restart();
        _burst = new();
        _lastCapture = -100;
        _stableSamples = 0;
        _adaptiveState = null; _adaptiveTarget = IntPtr.Zero; _pendingMode = null; _lastLogged = null;
        if (_adaptivePoll is null)
        {
            Closed += (_, _) => StopAdaptive();
            // Tela apagada ou sessão bloqueada: não fotografa a tela (AdaptiveTick); ao acender, lê na hora.
            global::WinStatusBar.Core.Presence.Changed += OnPresenceChanged;
            Closed += (_, _) => global::WinStatusBar.Core.Presence.Changed -= OnPresenceChanged;
            Activated += OnBarActivationChanged;
        }
        _overlayTransition ??= new BrushTransition { Duration = TimeSpan.FromMilliseconds(150) };
        Root.BackgroundTransition = _overlayTransition;
        if (!_adaptiveHooked) { WindowChangeEvents.Changed += OnWindowChanged; _adaptiveHooked = true; }
        // Papel de parede trocado (apresentação de slides, Spotlight, manual): a transição dele leva ~1 s; lê em rajada.
        if (!_wallpaperHooked && AppBar is not null) { AppBar.WallpaperChanged += (_, _) => { if (_adaptiveHooked) Burst(1500); }; _wallpaperHooked = true; }
        _adaptivePoll = Timer(1000, repeating: true, AdaptiveTick);
        _adaptiveSoon = Timer(40, repeating: false, AdaptiveTick);
        _adaptiveBurst = Timer(80, repeating: true, BurstTick);
        _adaptiveReveal = Timer(40, repeating: false, RevealOverlay);
        _adaptivePoll.Start();
        AdaptiveTick();
    }

    private bool AdaptiveEnabled => !_closing && _adaptiveHooked && _settings.Current.Backdrop == BackdropKind.Adaptive;

    private DispatcherQueueTimer Timer(int ms, bool repeating, Action tick)
    {
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.IsRepeating = repeating;
        int generation = _adaptiveCycle.Generation;
        t.Tick += (_, _) => { if (AdaptiveEnabled && _adaptiveCycle.Current(generation)) tick(); };
        return t;
    }

    /// <summary>
    /// A barra passou a ser ativada (clique na barra de comando, num menu, Alt+Espaço). A cada ativação/desativação o
    /// Windows tende a voltar ao fundo padrão: reaplica o mesmo fundo, sem desconectá-lo.
    /// </summary>
    private void OnBarActivationChanged(object sender, WindowActivatedEventArgs e)
    {
        if (!AdaptiveEnabled || _tint is null) return;
        int generation = _adaptiveCycle.Generation;
        _tint.Reapply();
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_tint is null || !AdaptiveEnabled || !_adaptiveCycle.Current(generation)) return;
            _tint.Reapply(); // de novo depois que o Windows terminar a troca de ativação
        });
    }

    private void StopAdaptive()
    {
        if (!_adaptiveHooked) return;
        _adaptiveCycle.Stop();
        _adaptivePoll?.Stop(); _adaptiveSoon?.Stop(); _adaptiveBurst?.Stop(); _adaptiveReveal?.Stop();
        WindowChangeEvents.Changed -= OnWindowChanged;
        _adaptiveHooked = false;
        _adaptiveState = null; _adaptiveTarget = IntPtr.Zero; _pendingOverlay = null;
        _adaptiveOwner = default;
        _pendingMode = null; _pendingTarget = 0;
        _lastMonitor = null;
        _lookCache.Clear();
        SetHaloBackground(null);
        Root.BackgroundTransition = null;
        ResetRegionContrast();
        UpdateDivider(null);
    }

    /// <summary>
    /// Evento de janela. Primeiro plano: aplica na hora a aparência memorizada da janela. Em seguida, leituras em rajada
    /// (a cada 80 ms, por meio segundo) acompanham a animação do Windows: minimizar, restaurar, mostrar a área de trabalho
    /// e trocar de janela atualizam fundo, texto e ícones em tempo real. Eventos de outros monitores são ignorados.
    /// </summary>
    private void OnWindowChanged(DisplayChange change)
    {
        if (!AdaptiveEnabled) return;
        var (ev, hwnd, _, _) = change;
        bool lost = ev is WindowChangeEvents.EVENT_OBJECT_DESTROY or WindowChangeEvents.EVENT_OBJECT_HIDE or WindowChangeEvents.EVENT_OBJECT_CLOAKED;
        bool foreground = ev == WindowChangeEvents.EVENT_SYSTEM_FOREGROUND;
        bool relevant = hwnd == _adaptiveTarget || hwnd == _pendingTarget || (foreground && _adaptiveActive)
            || (_lastMonitor is { } monitor && change.Affects(monitor.Bounds));
        if (lost)
        {
            _lookCache.Forget(hwnd);
            if (hwnd == _adaptiveTarget) { _adaptiveTarget = 0; _adaptiveOwner = default; _adaptiveActive = false; }
            if (hwnd == _pendingTarget) { _pendingMode = null; _pendingTarget = 0; }
        }
        if (!relevant || global::WinStatusBar.Core.Presence.Away) return;
        if (foreground || lost) _foregroundGeneration++;
        if (foreground) TryApplyCached(hwnd);
        // Um aviso logo depois de outro já será atendido pelo primeiro timer pendente.
        if (ev != WindowChangeEvents.EVENT_OBJECT_LOCATIONCHANGE && _adaptiveSoon is { IsRunning: false } soon)
            Restart(soon, ev == WindowChangeEvents.EVENT_SYSTEM_MOVESIZEEND ? 20 : 40);
        Burst(500);
    }

    /// <summary>Lê a cada 80 ms até <paramref name="ms"/> depois do último pedido; a última leitura confirma o estado final.</summary>
    private void Burst(int ms)
    {
        if (!AdaptiveEnabled) return;
        _burst.Request(Environment.TickCount64, ms);
        if (_adaptiveBurst is { IsRunning: false }) _adaptiveBurst.Start();
    }

    private void BurstTick()
    {
        if (!_burst.Running(Environment.TickCount64)) _adaptiveBurst!.Stop();
        AdaptiveTick();
    }

    private static void Restart(DispatcherQueueTimer timer, int ms)
    {
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(ms);
        timer.Start();
    }

    private bool OnThisMonitor(IntPtr hwnd)
    {
        if (_lastMonitor is not { } m || !GetWindowRect(hwnd, out var r)) return false;
        return r.Right > m.Bounds.Left && r.Left < m.Bounds.Right && r.Bottom > m.Bounds.Top && r.Top < m.Bounds.Bottom;
    }

    /// <summary>
    /// Troca imediata: a janela que veio para a frente já foi vista (maximizada neste monitor) → mesma aparência, na hora.
    /// Se a janela da barra de título continua a mesma mas perdeu o foco → a aparência inativa dela.
    /// </summary>
    private void TryApplyCached(IntPtr foreground)
    {
        AdaptiveSample? Read(nint hwnd, bool active)
        {
            if (!AdaptiveNative.IsZoomed(hwnd) || !OnThisMonitor(hwnd)) return null;
            var owner = WindowOwner.Read(hwnd);
            return owner == default ? null : _lookCache.Read(CacheKey(owner, active), Environment.TickCount64);
        }

        if (_lookCache.Count == 0) return;
        if (Read(foreground, true) is { } active) { ApplySample(active, trusted: true); return; }
        if (_adaptiveTarget != IntPtr.Zero && foreground != _adaptiveTarget && Read(_adaptiveTarget, false) is { } inactive)
            ApplySample(inactive, trusted: true);
    }

    private LookKey CacheKey(WindowOwner owner, bool active) =>
        new(owner, active, MonitorDevice, App.IsDarkTheme, owner == default ? null : TitleBarColorSampler.WindowTheme(owner.Handle));

    private void OnPresenceChanged(bool away)
    {
        int generation = _adaptiveCycle.Generation;
        if (!away) DispatcherQueue.TryEnqueue(() => { if (_adaptiveCycle.Current(generation)) AdaptiveTick(); });
    }

    /// <summary>Leitura fora da thread da interface (captura de tela ~6 ms); só uma por vez, com mais uma se pediram durante.</summary>
    private void AdaptiveTick()
    {
        if (!AdaptiveEnabled || global::WinStatusBar.Core.Presence.Away) return;
        long now = Environment.TickCount64;
        // A leitura periódica, a rajada e a confirmação podem coincidir no mesmo quadro.
        if (now - _lastCapture < 40)
        {
            if (_adaptiveSoon is { IsRunning: false } soon) Restart(soon, 40);
            return;
        }
        int cycle = _adaptiveCycle.Generation;
        if (!_adaptiveCycle.TryStart(cycle)) return;
        _lastMonitor = CurrentMonitor();
        if (_lastMonitor is not { } monitor) { _adaptiveCycle.Complete(cycle); return; }
        _lastCapture = now;
        int generation = _foregroundGeneration;
        var queue = DispatcherQueue;
        // Barra já transparente (sem cor por cima): a linha de cima dela mostra o papel de parede de verdade.
        bool barTransparent = _adaptiveState is AdaptiveState.Desktop or AdaptiveState.Windowed && _pendingOverlay is null
                              && Root.Background is SolidColorBrush { Color.A: 0 };
        Task.Run(() =>
        {
            try { return TitleBarColorSampler.Sample(monitor, SelfPid, barTransparent); }
            catch (Exception ex) { App.Log("Fundo adaptativo: leitura falhou: " + ex.Message); return null; }
        }).ContinueWith(t => queue.TryEnqueue(() =>
        {
            if (!_adaptiveCycle.Complete(cycle) || !AdaptiveEnabled || global::WinStatusBar.Core.Presence.Away) return;
            bool pending = _adaptiveCycle.TakePending();
            if (generation != _foregroundGeneration) pending = true;
            else if (t.Result is { } sample)
            {
                if (sample.Owner != default && sample.Owner != WindowOwner.Read(sample.Target)) pending = true;
                else ApplySample(sample, trusted: false);
            }
            if (pending && _adaptiveCycle.Current(cycle)) AdaptiveTick();
        }));
    }

    private void ApplySample(AdaptiveSample sample, bool trusted)
    {
        if (!AdaptiveEnabled) return;
        // Linha coberta (menu/painel da barra, outra janela na frente): leitura inválida, mantém o fundo como está.
        if (sample.Covered && _adaptiveState is not null) return;
        // Janela já conhecida que a leitura manda para o outro modo (ex.: no meio da animação ao restaurar as janelas):
        // mantém a aparência conhecida até uma segunda leitura confirmar a troca.
        var key = CacheKey(sample.Owner, sample.Active);
        if (!trusted && sample.Owner != default && _lookCache.Read(key, Environment.TickCount64) is { } known
            && known.State is AdaptiveState.Material or AdaptiveState.Maximized && sample.State is AdaptiveState.Material or AdaptiveState.Maximized
            && known.State != sample.State && !sample.FallbackLike && !(_pendingMode == sample.State && _pendingTarget == sample.Target))
        {
            _pendingMode = sample.State; _pendingTarget = sample.Target;
            if (_adaptiveTarget != sample.Target || _adaptiveState != known.State) ApplySample(known, trusted: true);
            Restart(_adaptiveSoon!, 150);
            return;
        }
        var decision = trusted || sample.Owner == default || sample.Owner != _adaptiveOwner ? ModeDecision.Apply
            : AdaptiveLogic.DecideMode(_adaptiveState, _adaptiveTarget, sample.State, sample.Target, sample.FallbackLike, _pendingMode, _pendingTarget);
        if (decision == ModeDecision.WaitForConfirmation)
        {
            // Primeira leitura pedindo outro modo na mesma janela: confere de novo antes de trocar.
            _pendingMode = sample.State; _pendingTarget = sample.Target;
            Restart(_adaptiveSoon!, 150);
            return;
        }
        _pendingMode = null; _pendingTarget = 0;
        var state = decision == ModeDecision.KeepCurrentMode ? _adaptiveState!.Value : sample.State;
        bool changed = state != _adaptiveState || sample.Target != _adaptiveTarget || sample.Active != _adaptiveActive;
        Render(sample, state);
        if (!trusted && sample.Target != IntPtr.Zero && state is AdaptiveState.Material or AdaptiveState.Maximized or AdaptiveState.Painted)
        {
            _lookCache.Set(key, sample with { State = state, Covered = false }, Environment.TickCount64);
        }
        string summary = $"{state}{(state == AdaptiveState.Material ? " " + sample.Material + (sample.Active ? " ativo" : " inativo") : string.Empty)} · {sample.Target}";
        if (summary != _lastLogged && !trusted)
        {
            _lastLogged = summary;
            App.Log($"Fundo adaptativo ({MonitorDevice}): {state}{(state == AdaptiveState.Material ? " " + sample.Material : string.Empty)}"
                    + $"{(decision == ModeDecision.KeepCurrentMode ? " (mantido: cor de reserva)" : string.Empty)} · {sample.Describe()}"
                    + (sample.Info.Length > 0 ? " · " + sample.Info : string.Empty));
        }
        _adaptiveState = state; _adaptiveTarget = sample.Target; _adaptiveActive = sample.Active;
        _adaptiveOwner = sample.Owner;
        // Verificação de segurança: 1 s logo depois de mudanças; 3 s quando tudo está parado.
        _stableSamples = changed ? 0 : _stableSamples + 1;
        // Barra transparente: o papel de parede pode mudar sem aviso (apresentação de slides); confere a cada 1 s.
        var interval = TimeSpan.FromMilliseconds(state is AdaptiveState.Desktop or AdaptiveState.Windowed || _stableSamples < 5 ? 1000 : 3000);
        if (_adaptivePoll is not null && _adaptivePoll.Interval != interval) _adaptivePoll.Interval = interval;
    }

    private void SetHaloBackground(Color? color)
    {
        if (_agentContour is not null) _agentContour.HaloBackground = color;
        if (_commandGlow is not null) _commandGlow.HaloBackground = color;
    }

    private static (ElementTheme Theme, Color? Text) TextFor(IEnumerable<Color> backgrounds)
    {
        var dark = (ThemeBrushes.ForTheme("TextFillColorPrimaryBrush", ElementTheme.Light) as SolidColorBrush)?.Color;
        var light = (ThemeBrushes.ForTheme("TextFillColorPrimaryBrush", ElementTheme.Dark) as SolidColorBrush)?.Color;
        return AdaptiveLogic.UseDarkText(backgrounds, dark, light)
            ? (ElementTheme.Light, dark) : (ElementTheme.Dark, light);
    }

    private void Render(AdaptiveSample sample, AdaptiveState state)
    {
        SetHaloBackground(state is AdaptiveState.Maximized or AdaptiveState.Material or AdaptiveState.Painted
            ? sample.Color : null);
        var appTheme = App.IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
        switch (state)
        {
            case AdaptiveState.Material:
            {
                var theme = sample.WindowDark is bool dark ? (dark ? ElementTheme.Dark : ElementTheme.Light) : appTheme;
                var cover = sample.Color ?? (theme == ElementTheme.Dark ? AdaptiveLogic.DarkFallback : AdaptiveLogic.LightFallback);
                bool swapped = EnsureMaterialBase(sample.Material, sample.Active, theme, cover);
                if (_backdrop is null)
                {
                    var readable = TextFor([cover]);
                    theme = readable.Theme;
                    cover = AdaptiveLogic.EnsureContrast(cover, theme == ElementTheme.Light, readable.Text);
                    if (_pendingOverlay is not null || Root.Background is not SolidColorBrush brush || brush.Color != cover)
                        CoverNow(cover);
                }
                else ShowOverlay(Clear(cover), afterSwap: swapped);
                SetBarTheme(theme);
                UpdateDivider(AdaptiveLogic.Divider(state, cover, theme == ElementTheme.Dark));
                break;
            }
            case AdaptiveState.Maximized when sample.Color is { } fill:
                // Cor sólida por cima; a base (material ou transparente) fica por baixo, sem ser recriada.
                var solidText = TextFor([fill]);
                fill = AdaptiveLogic.EnsureContrast(fill, solidText.Theme == ElementTheme.Light, solidText.Text);
                if (_backdrop is null) EnsureTransparentBase(fill);
                ShowOverlay(new SolidColorBrush(fill), afterSwap: false);
                SetBarTheme(solidText.Theme);
                UpdateDivider(AdaptiveLogic.Divider(state, fill, App.IsDarkTheme));
                break;
            case AdaptiveState.Painted when sample.Stops is { Count: >= 2 } stops:
                if (_backdrop is null) EnsureTransparentBase(sample.Color ?? stops[0].Color);
                var gradientText = TextFor(stops.Select(stop => stop.Color));
                ShowOverlay(Gradient(stops, gradientText.Theme == ElementTheme.Light, gradientText.Text), afterSwap: false);
                SetBarTheme(gradientText.Theme);
                UpdateDivider(AdaptiveLogic.Divider(state, sample.Color ?? stops[0].Color, App.IsDarkTheme));
                break;
            case AdaptiveState.Segments:
            {
                // Janela na metade da tela ou duas lado a lado: cor sólida do tema do Windows, sem seguir as barras de título.
                var solid = App.IsDarkTheme ? AdaptiveLogic.DarkFallback : AdaptiveLogic.LightFallback;
                if (_backdrop is null) EnsureTransparentBase(solid);
                ShowOverlay(new SolidColorBrush(solid), afterSwap: false);
                SetBarTheme(appTheme);
                UpdateDivider(AdaptiveLogic.Divider(state, solid, App.IsDarkTheme));
                break;
            }
            default:
            {
                var previous = (Root.Background as SolidColorBrush)?.Color ?? sample.Color ?? AdaptiveLogic.DarkFallback;
                bool swapped = EnsureTransparentBase(previous);
                ShowOverlay(Clear(previous), afterSwap: swapped);
                var global = state is AdaptiveState.Desktop or AdaptiveState.Windowed ? ContrastTheme(sample.Luminance, appTheme) : appTheme;
                SetBarTheme(global);
                UpdateDivider(AdaptiveLogic.Divider(state, null, App.IsDarkTheme));
                // Transparente: cada parte da barra escolhe texto e ícones pelo papel de parede atrás dela.
                ApplyRegionContrast(sample, global, appTheme);
                return;
            }
        }
        ResetRegionContrast();
    }

    /// <summary>Partes da barra que seguem o papel de parede (texto e ícones); botões com fundo próprio ficam de fora.</summary>
    private IEnumerable<FrameworkElement> ContrastRegions()
    {
        foreach (var e in new FrameworkElement?[] { TaskArea, NetworkModule, CpuModule, RamModule, GpuModule, BatteryModule })
            if (e is not null) yield return e;
        foreach (var c in QuotasModule.Children.OfType<FrameworkElement>()) yield return c;
        foreach (var c in ShortcutsModule.Children.OfType<FrameworkElement>()) yield return c;
    }

    /// <summary>
    /// Barra transparente: texto e ícones de cada parte claros ou escuros conforme o papel de parede logo atrás dela
    /// (contraste de acessibilidade, com folga para não alternar). Os botões com fundo próprio (pílula do agente e a caixa
    /// "Pergunte à sua IA") ficam no tema do Windows, como pedido.
    /// </summary>
    private void ApplyRegionContrast(AdaptiveSample sample, ElementTheme global, ElementTheme appTheme)
    {
        AgentModule.RequestedTheme = appTheme;
        CommandHost.RequestedTheme = appTheme;
        void Fallback()
        {
            foreach (var el in ContrastRegions()) if (el.RequestedTheme != ElementTheme.Default) el.RequestedTheme = ElementTheme.Default;
        }
        if (sample.Wallpaper is not { Count: > 0 } blocks || Root.XamlRoot is null || !GetWindowRect(_hwnd, out var win)) { Fallback(); return; }
        // Uma cor só para a barra inteira (pedido de 16/11/2026): mede o papel de parede sob cada parte com texto e escolhe
        // branco ou preto pelo maior contraste no PIOR ponto. Folga de 15% para manter a cor atual e não piscar.
        double scale = Root.XamlRoot.RasterizationScale;
        var regions = ContrastRegions().Where(e => e.Visibility == Visibility.Visible && e.ActualWidth > 0).ToList();
        var under = new HashSet<Color>();
        foreach (var el in regions)
        {
            var t = el.TransformToVisual(Root);
            var a = t.TransformPoint(new Windows.Foundation.Point(0, 0));
            var b = t.TransformPoint(new Windows.Foundation.Point(el.ActualWidth, 0));
            int left = win.Left + (int)(a.X * scale), right = win.Left + (int)(b.X * scale);
            foreach (var block in blocks)
                if (block.X > left - 32 && block.X < right + 32) under.Add(block.Color);
        }
        if (under.Count == 0) { Fallback(); return; }
        bool currentDarkText = regions.FirstOrDefault()?.RequestedTheme switch
        { ElementTheme.Light => true, ElementTheme.Dark => false, _ => global == ElementTheme.Light };
        var dark = (ThemeBrushes.ForTheme("TextFillColorPrimaryBrush", ElementTheme.Light) as SolidColorBrush)?.Color;
        var light = (ThemeBrushes.ForTheme("TextFillColorPrimaryBrush", ElementTheme.Dark) as SolidColorBrush)?.Color;
        bool darkText = AdaptiveLogic.UseDarkText(under, dark, light, currentDarkText);
        var theme = darkText ? ElementTheme.Light : ElementTheme.Dark;
        foreach (var el in regions) if (el.RequestedTheme != theme) el.RequestedTheme = theme;
    }

    /// <summary>Barra com cor ou material: tudo volta a seguir o tema da barra inteira.</summary>
    private void ResetRegionContrast()
    {
        if (AgentModule.RequestedTheme != ElementTheme.Default) AgentModule.RequestedTheme = ElementTheme.Default;
        if (CommandHost.RequestedTheme != ElementTheme.Default) CommandHost.RequestedTheme = ElementTheme.Default;
        foreach (var el in ContrastRegions()) if (el.RequestedTheme != ElementTheme.Default) el.RequestedTheme = ElementTheme.Default;
    }

    /// <summary>
    /// Base com o material da janela. Mesmo tipo: só atualiza estado ativo/inativo, tema e Mica ↔ Mica Alt, sem recriar
    /// (o Windows anima a transição igual à da barra de título). Outro tipo: troca coberto pela cor <paramref name="cover"/>.
    /// Devolve true quando trocou a base (a camada de cima é revelada logo depois).
    /// </summary>
    private bool EnsureMaterialBase(BackdropKind kind, bool active, ElementTheme theme, Color cover)
    {
        _backdropConfig ??= new SystemBackdropConfiguration();
        _backdropConfig.IsInputActive = active;
        _backdropConfig.Theme = theme == ElementTheme.Dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        try
        {
            if (_backdrop is MicaController mica && kind is BackdropKind.Mica or BackdropKind.MicaAlt)
            {
                var micaKind = kind == BackdropKind.MicaAlt ? MicaKind.BaseAlt : MicaKind.Base;
                if (mica.Kind != micaKind) mica.Kind = micaKind;
                return false;
            }
            if (_backdrop is DesktopAcrylicController && kind == BackdropKind.Acrylic) return false;
        }
        catch (Exception ex) { App.Log("Fundo adaptativo: ajuste do material: " + ex.Message); }
        if (_backdrop is null && !_materialRetry.CanTry(kind, Environment.TickCount64)) return false;
        CoverNow(cover);
        SystemBackdrop = null; _tint = null;
        _backdrop?.Dispose(); _backdrop = null;
        if (ApplyMaterial(kind, 0)) return true;
        _materialRetry.Failed(kind, Environment.TickCount64);
        return false;
    }

    /// <summary>Base transparente (papel de parede). Se havia material, troca coberto pela cor <paramref name="cover"/>.</summary>
    private bool EnsureTransparentBase(Color cover)
    {
        if (_backdrop is null && _tint is not null && ReferenceEquals(SystemBackdrop, _tint)) return false;
        if (_backdrop is not null) CoverNow(cover);
        SystemBackdrop = null;
        _backdrop?.Dispose(); _backdrop = null;
        _tint = new TintBackdrop();
        _tint.SetColor(Color.FromArgb(0, 0, 0, 0), animate: false);
        SystemBackdrop = _tint;
        return true;
    }

    /// <summary>Camada de cima opaca na hora (sem transição): esconde a troca da base.</summary>
    private void CoverNow(Color cover)
    {
        _adaptiveReveal?.Stop(); _pendingOverlay = null;
        Root.BackgroundTransition = null;
        ResetRegionContrast();
        Root.Background = new SolidColorBrush(Color.FromArgb(255, cover.R, cover.G, cover.B));
    }

    /// <summary>
    /// Camada de cima com transição. Logo depois de trocar a base, espera um instante para a base nova já estar desenhada
    /// sob a cobertura e só então revela (senão a transição sairia do mesmo quadro da troca).
    /// </summary>
    private void ShowOverlay(Brush brush, bool afterSwap)
    {
        if (afterSwap || _adaptiveReveal is { IsRunning: true })
        {
            _pendingOverlay = brush;
            if (afterSwap) Restart(_adaptiveReveal!, 40);
            return;
        }
        SetOverlay(brush);
    }

    private void RevealOverlay()
    {
        if (_pendingOverlay is not { } brush || !AdaptiveEnabled) return;
        _pendingOverlay = null;
        SetOverlay(brush);
    }

    private void SetOverlay(Brush brush)
    {
        if (Root.BackgroundTransition is null && _overlayTransition is not null) Root.BackgroundTransition = _overlayTransition;
        if (Same(Root.Background, brush)) return;
        Root.Background = brush;
    }

    /// <summary>Mesmo pincel (cor ou degradê quase iguais): não redesenha a barra a cada leitura.</summary>
    private static bool Same(Brush? current, Brush next) => (current, next) switch
    {
        (SolidColorBrush a, SolidColorBrush b) => a.Color.A == b.Color.A && Distance(a.Color, b.Color) <= 1,
        (LinearGradientBrush a, LinearGradientBrush b) => a.GradientStops.Count == b.GradientStops.Count
            && !a.GradientStops.Where((s, i) => Math.Abs(s.Offset - b.GradientStops[i].Offset) > 0.001 || Distance(s.Color, b.GradientStops[i].Color) > 1).Any(),
        _ => false,
    };

    private static SolidColorBrush Clear(Color from) => new(Color.FromArgb(0, from.R, from.G, from.B));

    private static LinearGradientBrush Gradient(IReadOnlyList<(double Offset, Color Color)> stops, bool dark, Color? text)
    {
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0.5), EndPoint = new Windows.Foundation.Point(1, 0.5) };
        foreach (var (offset, c) in stops) brush.GradientStops.Add(new GradientStop { Offset = offset, Color = AdaptiveLogic.EnsureContrast(c, dark, text) });
        return brush;
    }

    private Microsoft.UI.Xaml.Shapes.Rectangle? _divider;

    /// <summary>
    /// Linha de 1 pixel físico na base da barra (cor de <see cref="AdaptiveLogic.Divider"/>), com fade. O pincel só é trocado
    /// quando a cor da linha muda: refazê-lo a cada leitura não piscava, mas não há por quê.
    /// </summary>
    private void UpdateDivider(Color? line)
    {
        if (!_settings.Current.AdaptiveDivider) line = null; // desligada nas configurações
        var fill = line;
        if (_divider is null)
        {
            if (fill is null) return;
            _divider = new Microsoft.UI.Xaml.Shapes.Rectangle
            {
                VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Opacity = 0,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) },
            };
            Microsoft.UI.Xaml.Controls.Grid.SetColumnSpan(_divider, 99); Microsoft.UI.Xaml.Controls.Grid.SetRowSpan(_divider, 99);
            Root.Children.Add(_divider);
        }
        double scale = Root.XamlRoot?.RasterizationScale ?? 1;
        _divider.Height = 1 / Math.Max(1, scale);
        if (fill is { } c)
        {
            if ((_divider.Fill as SolidColorBrush)?.Color != c) _divider.Fill = new SolidColorBrush(c);
            if (_divider.Opacity != 1) _divider.Opacity = 1;
        }
        else if (_divider.Opacity != 0) _divider.Opacity = 0;
    }

    /// <summary>
    /// Barra transparente: texto e ícones escuros sobre papel de parede claro e claros sobre escuro, pelo contraste de
    /// acessibilidade (com folga para não alternar num fundo de brilho médio). Sem leitura, o tema do Windows.
    /// </summary>
    private ElementTheme ContrastTheme(double? luminance, ElementTheme fallback)
    {
        bool? current = ScaleHost.RequestedTheme switch { ElementTheme.Light => true, ElementTheme.Dark => false, _ => null };
        return AdaptiveLogic.DarkTextFor(luminance, current) switch { true => ElementTheme.Light, false => ElementTheme.Dark, null => fallback };
    }

    /// <summary>
    /// Tema só do conteúdo da barra (texto, ícones, pílulas). A raiz da janela fica no tema do Windows: menus e painéis
    /// que abrem da barra herdam dela, e não ficam com acrílico claro e texto branco quando o papel de parede é claro.
    /// </summary>
    private void SetBarTheme(ElementTheme theme)
    {
        if (ScaleHost.RequestedTheme == theme) return;
        ScaleHost.RequestedTheme = theme;
    }

    private static int Distance(Color a, Color b)
        => Math.Abs(a.A - b.A) + Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    private static class AdaptiveNative
    {
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hwnd);
    }
}

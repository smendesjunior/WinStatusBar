using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT;
using WinRT.Interop;
using WinStatusBar.Clip;
using WinStatusBar.Core.Clip;
using WinStatusBar.Core.QuickActions;
using WinStatusBar.Services;
using static WinStatusBar.Interop.Win32;

namespace WinStatusBar.Views;

/// <summary>Janela compacta da conversa: independente, arrastável e com acrílico ativo.</summary>
internal sealed class ChatPanelWindow : Window
{
    private readonly FrameworkElement _body;
    private readonly FrameworkElement _composer;
    private readonly Grid _root;
    private readonly double _width;
    private MonitorInfo? _monitor;
    private bool _center, _resizing, _disposing, _dragging;
    private (int X, int Y)? _dragged;
    private bool _hasConversation;
    private bool _resizeQueued;
    private bool _preparingLayout;
    public bool IsOpen { get; private set; }
    public Func<bool>? IsSending { get; init; }
    public bool HasInputFocus => IsOpen && !_cloaked && GetForegroundWindow() == _hwnd;
    public event Action? Opened;
    public event Action? Hidden;

    private readonly Func<double> _desiredHeight;
    private readonly Border _frame;
    private readonly IntPtr _hwnd;
    private readonly ClipShelfShadow _shadow;
    private static readonly SUBCLASSPROC FrameProc = FilterFrame;

    // O presenter pode restaurar a moldura ao ativar a janela. Mantém o acrílico até o recorte externo.
    private static unsafe IntPtr FilterFrame(IntPtr hwnd, uint msg, IntPtr w, IntPtr l, UIntPtr id, IntPtr data)
    {
        if (msg == WM_NCCALCSIZE && w != IntPtr.Zero) return IntPtr.Zero;
        var result = DefSubclassProc(hwnd, msg, w, l);
        if (msg == WM_STYLECHANGING && l != IntPtr.Zero)
        {
            var style = (STYLESTRUCT*)l;
            if ((int)w == GWL_STYLE) style->styleNew &= ~FrameStyles;
            if ((int)w == GWL_EXSTYLE) style->styleNew &= ~(FrameExStyles & ~(uint)WS_EX_APPWINDOW);
        }
        return result;
    }
    private (int Width, int Height, int Radius) _shape;
    private DesktopAcrylicController? _acrylic;
    private readonly SystemBackdropConfiguration _backdrop = new() { IsInputActive = true };
    private readonly Visual _visual;
    private readonly ClipShelfMotion _motion = new();
    /// <summary>Margem do conteúdo até a borda da janela.</summary>
    private const double FramePadding = 14;
    // Moldura, recorte do HWND e sombra compartilham o centro da curva do campo.
    private const double FrameRadius = ChatFluentSkin.CardRadius + FramePadding;
    private const double FrameExtra = FramePadding * 2;

    /// <summary>
    /// Tema atual a cada abertura (o tema do Windows pode ter mudado desde que a janela foi criada): conteúdo, fundo
    /// e contorno no mesmo tema. Fundo nas cores dos menus do Windows 11, quase opaco para manter a leitura.
    /// </summary>
    private void ApplyTheme()
    {
        bool dark = App.IsDarkTheme;
        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        bool contrast = ChatFluentSkin.IsHighContrast;
        var fallback = dark ? Color.FromArgb(255, 41, 42, 44) : Color.FromArgb(255, 247, 247, 248);
        if (_acrylic is not null)
        {
            _backdrop.Theme = dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
            _acrylic.TintColor = dark ? Color.FromArgb(255, 32, 33, 36) : Color.FromArgb(255, 250, 250, 251);
            _acrylic.TintOpacity = dark ? .28f : .15f;
            _acrylic.LuminosityOpacity = dark ? .77f : .56f;
            _acrylic.FallbackColor = fallback;
        }
        _frame.Background = contrast ? ThemeBrushes.Get("SolidBackgroundFillColorBaseBrush")
            : new SolidColorBrush(_acrylic is null ? fallback : Microsoft.UI.Colors.Transparent);
        _frame.BorderBrush = contrast ? ThemeBrushes.Get("TextFillColorPrimaryBrush") : null;
        _frame.BorderThickness = new Thickness(contrast ? 1 : 0);
        _frame.Padding = new Thickness(FramePadding - (contrast ? 1 : 0));
        if (IsOpen) SyncFrame();
        ThemeApplied?.Invoke();
    }

    private void InitializeAcrylic()
    {
        try
        {
            if (!DesktopAcrylicController.IsSupported()) return;
            _acrylic = new DesktopAcrylicController { Kind = DesktopAcrylicKind.Base };
            if (_acrylic.AddSystemBackdropTarget(this.As<ICompositionSupportsSystemBackdrop>()))
            {
                _acrylic.SetSystemBackdropConfiguration(_backdrop);
                return;
            }
        }
        catch (Exception ex) { App.Log($"Acrílico da conversa: {ex.Message}"); }
        _acrylic?.Dispose();
        _acrylic = null;
    }

    private void SyncFrame()
    {
        if (_disposing || !GetWindowRect(_hwnd, out var rect) || rect.Width < 1 || rect.Height < 1) return;
        uint dpi = Native.GetDpiForWindow(_hwnd);
        var bounds = new ClipBarLayout(rect.Left, rect.Top, rect.Width, rect.Height);
        int radius = Math.Min(Math.Min(rect.Width, rect.Height) / 2, (int)Math.Round(FrameRadius * (dpi == 0 ? 1 : dpi / 96d)));
        if (_shape != (bounds.Width, bounds.Height, radius))
        {
            _shape = (bounds.Width, bounds.Height, radius);
            _shadow.ApplyRegion(bounds.Width, bounds.Height, radius);
        }
        _shadow.Position(bounds.X, bounds.Y, bounds.Width, bounds.Height, radius, dpi, show: !_cloaked);
    }

    /// <summary>Depois de cada aplicação de tema: o conteúdo do chat atualiza as cores próprias sem ser recriado.</summary>
    public event Action? ThemeApplied;

    /// <summary>Tema do Windows mudou com o chat vivo (aberto ou oculto): reaplica o visual.</summary>
    public void RefreshTheme() { if (!_disposing) ApplyTheme(); }

    /// <param name="desiredHeight">
    /// Altura natural do conteúdo (DIPs), somada pelas partes. Não usar body.DesiredSize: o WinUI limita esse valor
    /// à altura atual da janela, e o painel nunca cresceria além do tamanho em que abriu (o campo ficava cortado).
    /// </param>
    public ChatPanelWindow(FrameworkElement body, FrameworkElement dragHandle, FrameworkElement composer, double width, Func<double> desiredHeight)
    {
        Title = "Conversa · WinStatusBar";
        _body = body; _composer = composer; _width = width; _desiredHeight = desiredHeight;
        body.VerticalAlignment = VerticalAlignment.Top;
        _frame = new Border { CornerRadius = new CornerRadius(FrameRadius), Child = body };
        _root = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        _root.Children.Add(_frame); Content = _root;
        ElementCompositionPreview.SetIsTranslationEnabled(body, true);
        _visual = ElementCompositionPreview.GetElementVisual(body);
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsMaximizable = false; presenter.IsMinimizable = false;
        presenter.IsResizable = false; presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
#if DEBUG
        AppWindow.IsShownInSwitchers = true;
        AppWindow.Title = "Conversa · WinStatusBar (diagnóstico)";
#else
        AppWindow.IsShownInSwitchers = false;
#endif
        if (File.Exists(App.IconPath)) AppWindow.SetIcon(App.IconPath);
        var hwnd = WindowNative.GetWindowHandle(this);
        SetWindowSubclass(hwnd, FrameProc, 1, IntPtr.Zero);
        EnforceChromeless(hwnd);
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
#if DEBUG
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (ex & ~WS_EX_TOOLWINDOW) | WS_EX_APPWINDOW);
#else
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (ex & ~WS_EX_APPWINDOW) | WS_EX_TOOLWINDOW);
#endif
        _hwnd = hwnd;
        _shadow = new ClipShelfShadow(hwnd, elevated: true);
        InitializeAcrylic();
        ApplyTheme();
        AppWindow.Changed += (_, e) =>
        {
            if (IsOpen && !_resizing && (e.DidPositionChange || e.DidSizeChange)) SyncFrame();
        };
        Closed += (_, _) =>
        {
            _disposing = true;
            RemoveWindowSubclass(hwnd, FrameProc, 1);
            _shadow.Dispose();
            _acrylic?.Dispose();
        };
        _root.Loaded += (_, _) => App.Log($"Chat: conteúdo carregado {_root.ActualWidth:0}x{_root.ActualHeight:0}");
        AttachDrag(dragHandle);
        AppWindow.Closing += (_, e) => { if (!_disposing) { e.Cancel = true; Hide(); } };
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated || !IsOpen || _disposing || IsSending?.Invoke() == true) return;
            // A inicialização da IA (ex.: Qira) e as ferramentas podem ativar outra janela.
            // Não feche ao perder foco durante o envio nem aplique um evento de uma abertura anterior.
            int opening = _showToken;
            // Aguarda a troca de foco para identificar a nova janela. Menus e diálogos
            // pertencentes ao chat continuam funcionando sem fechar o painel por engano.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!IsOpen || _disposing || opening != _showToken || IsSending?.Invoke() == true) return;
                var foreground = GetForegroundWindow();
                if (foreground == hwnd || (foreground != IntPtr.Zero && GetAncestor(foreground, 3 /* GA_ROOTOWNER */) == hwnd)) return;
                Hide();
            });
        };
        body.LayoutUpdated += (_, _) =>
        {
            if (_resizeQueued || _monitor is null || _disposing || !IsOpen || _preparingLayout || _dragging) return;
            _resizeQueued = true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _resizeQueued = false;
                if (!_disposing && IsOpen) ResizeToContent();
            });
        };
        // A janela existe desde já, oculta do compositor (DWM cloak), e o WinUI a desenha em segundo plano.
        // Esconder a janela (Hide) descartava o desenho; ao reabrir o Windows mostrava 1 quadro preto e o fundo
        // vazio por ~30–100 ms antes do conteúdo. Oculta assim, ela não recebe cliques nem aparece no Alt+Tab.
        Cloak(true);
        AppWindow.Show(false);
        // Não medir/redimensionar dentro de SizeChanged: Measure com altura infinita
        // invalida o layout que acabou de ser calculado e pode impedir o primeiro frame.
    }

    private void AttachDrag(FrameworkElement dragHandle)
    {
        uint pointer = 0;
        PointInt32 before = default;
        PointInt32 last = default;
        int dx = 0, dy = 0;
        bool mouse = false;
        var mouseDrag = DispatcherQueue.CreateTimer();
        mouseDrag.Interval = TimeSpan.FromMilliseconds(8);
        mouseDrag.Tick += (_, _) =>
        {
            if (_dragging && GetCursorPos(out var cursor)) MoveTo(cursor.X - dx, cursor.Y - dy);
        };
        dragHandle.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(_root);
            if (_dragging || !point.Properties.IsLeftButtonPressed) return;
            var source = e.OriginalSource as DependencyObject;
            while (source is not null && source != dragHandle)
            {
                if (source is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return;
                source = VisualTreeHelper.GetParent(source);
            }
            if (source != dragHandle || !dragHandle.CapturePointer(e.Pointer)) return;
            pointer = e.Pointer.PointerId;
            before = last = AppWindow.Position;
            double scale = _root.XamlRoot.RasterizationScale;
            dx = (int)Math.Round(point.Position.X * scale);
            dy = (int)Math.Round(point.Position.Y * scale);
            mouse = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;
            if (mouse && GetCursorPos(out var cursor))
                (dx, dy) = (cursor.X - before.X, cursor.Y - before.Y);
            _dragging = true;
            // A captura do WinUI pode agrupar movimentos do mouse. Acompanhe o cursor
            // no intervalo de um quadro mesmo quando a ilha ainda não entregou o evento.
            if (mouse) mouseDrag.Start();
            e.Handled = true;
        };
        void MoveTo(int x, int y)
        {
            if (_disposing || !IsOpen || (last.X == x && last.Y == y)) return;
            if (SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER))
                last = new PointInt32(x, y);
        }
        // Primeiro deslocamento já move a janela. Coordenadas de tela evitam realimentar
        // o deslocamento do HWND nos eventos seguintes. Sem laço modal nem espera de arraste.
        void Move(PointerRoutedEventArgs e)
        {
            if (_disposing || !IsOpen) return;
            int x, y;
            if (mouse && GetCursorPos(out var pt))
                (x, y) = (pt.X, pt.Y);
            else
            {
                var pos = e.GetCurrentPoint(_root).Position;
                var origin = AppWindow.Position;
                double scale = _root.XamlRoot.RasterizationScale;
                x = origin.X + (int)Math.Round(pos.X * scale);
                y = origin.Y + (int)Math.Round(pos.Y * scale);
            }
            MoveTo(x - dx, y - dy);
        }
        dragHandle.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (!_dragging || e.Pointer.PointerId != pointer) return;
            Move(e);
            e.Handled = true;
        }), true);
        void Finish()
        {
            if (!_dragging) return;
            _dragging = false;
            mouseDrag.Stop();
            if (_disposing || !IsOpen) return;
            var after = last;
            if (before.X == after.X && before.Y == after.Y) { ResizeToContent(); return; }
            _dragged = (after.X, after.Y);
            int cx = after.X + AppWindow.Size.Width / 2, cy = after.Y + AppWindow.Size.Height / 2;
            _monitor = GetMonitors().FirstOrDefault(m => m.Bounds.Left <= cx && cx < m.Bounds.Right
                && m.Bounds.Top <= cy && cy < m.Bounds.Bottom) ?? _monitor;
            ResizeToContent();
        }
        dragHandle.PointerReleased += (_, e) =>
        {
            if (!_dragging || e.Pointer.PointerId != pointer) return;
            Move(e);
            Finish();
            dragHandle.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        };
        dragHandle.PointerCaptureLost += (_, e) => { if (e.Pointer.PointerId == pointer) Finish(); };
        dragHandle.PointerCanceled += (_, e) => { if (e.Pointer.PointerId == pointer) Finish(); };
        Hidden += () => { if (_dragging) { Finish(); dragHandle.ReleasePointerCaptures(); } };
    }

    public void ShowAt(FrameworkElement anchor, MonitorInfo monitor, bool center = false)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        bool firstTime = _monitor is null;
        _monitor = monitor;
        _center = center;
        _dragged = null;
        ApplyTheme();
        bool resized = PrepareLayout();
        var fg = GetForegroundWindow();
        if (fg != _hwnd && fg != IntPtr.Zero) _returnFocusTo = fg;
        _root.IsHitTestVisible = true;
        IsOpen = true; Activate();
        int token = ++_showToken;
        if (!_cloaked || (!firstTime && !resized && ContentReady()))
        {
            // Já desenhado no tamanho certo: aparece no mesmo quadro.
            Reveal(token, elapsed);
        }
        else
        {
            // Primeira abertura ou tamanho novo: espera o WinUI desenhar o novo layout (2 quadros + 60 ms) antes de mostrar.
            int frames = 0;
            void OnRendering(object? sender, object e)
            {
                if (token != _showToken || !IsOpen || !_cloaked || _disposing) { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering; return; }
                if (!ContentReady()) { frames = 0; return; }
                if (++frames < 2) return;
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
                Reveal(token, elapsed);
            }
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering;
            var fallback = DispatcherQueue.CreateTimer();
            fallback.Interval = TimeSpan.FromMilliseconds(100); fallback.IsRepeating = true;
            fallback.Tick += (_, _) =>
            {
                if (token != _showToken || !IsOpen || !_cloaked || _disposing) { fallback.Stop(); return; }
                if (!ContentReady()) PrepareLayout();
                if (ContentReady()) { fallback.Stop(); Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering; Reveal(token, elapsed); }
            };
            fallback.Start();
        }
    }

    private IntPtr _returnFocusTo;

    private int _showToken;
    private bool _cloaked;

    private bool PrepareLayout()
    {
        if (_monitor is null || _preparingLayout) return false;
        _preparingLayout = true;
        try
        {
            // Mede a altura natural antes de consultar DesiredSize. O tamanho antigo da janela
            // deixava a linha Star ocupar o espaço e empurrava o compositor para fora do viewport.
            _body.Measure(new Windows.Foundation.Size(_width, double.PositiveInfinity));
            bool resized = ResizeToContent();
            double scale = _root.XamlRoot?.RasterizationScale ?? _monitor.Dpi / 96.0;
            var size = AppWindow.ClientSize;
            var logical = new Windows.Foundation.Size(size.Width / scale, size.Height / scale);
            _root.Measure(logical);
            _root.Arrange(new Windows.Foundation.Rect(0, 0, logical.Width, logical.Height));
            _root.UpdateLayout();
            return resized;
        }
        finally { _preparingLayout = false; }
    }

    private bool ContentReady()
    {
        if (_composer.ActualHeight < 1 || _composer.ActualWidth < 1 || _root.ActualHeight < 1) return false;
        var position = _composer.TransformToVisual(_root).TransformPoint(new Windows.Foundation.Point());
        return position.Y >= 0 && position.Y + _composer.ActualHeight <= _root.ActualHeight + 2;
    }

    private void Reveal(int token, System.Diagnostics.Stopwatch elapsed)
    {
        if (token != _showToken || !IsOpen || _disposing || (_cloaked && !ContentReady())) return;
        Animate(opening: true);
        Cloak(false);
        SyncFrame();
        Activate();
        WinStatusBar.Clip.Native.ForceForeground(_hwnd);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (IsOpen && !_cloaked && GetForegroundWindow() == _hwnd) Opened?.Invoke();
        });
        App.Log($"Chat: abertura pronta em {elapsed.ElapsedMilliseconds} ms · compositor {_composer.ActualWidth:0}x{_composer.ActualHeight:0} · janela {_root.ActualWidth:0}x{_root.ActualHeight:0}");
    }

    public bool FocusInput(TextBox input)
    {
        // A logical XAML focus while cloaked/inactive does not start the text caret.
        if (!IsOpen || _cloaked || GetForegroundWindow() != _hwnd) return false;
        var island = _root.XamlRoot.ContentIsland;
        var controller = Microsoft.UI.Input.InputFocusController.GetForIsland(island);
        bool hadNativeFocus = controller.HasFocus;
        bool nativeFocus = controller.TrySetFocus() && controller.HasFocus;
        bool focused = input.Focus(FocusState.Keyboard);
        bool actual = ReferenceEquals(FocusManager.GetFocusedElement(_root.XamlRoot), input);
        App.Log($"Chat: foco de entrada confirmado={nativeFocus && focused && actual}, ilhaAntes={hadNativeFocus}, ilhaDepois={controller.HasFocus}, estado={input.FocusState}");
        return nativeFocus && focused && actual;
    }

    private void Cloak(bool on)
    {
        if (_cloaked == on) return;
        if (on) _shadow.Hide();
        int value = on ? 1 : 0;
        DwmSetWindowAttribute(_hwnd, 13 /* DWMWA_CLOAK */, ref value, sizeof(int));
        _cloaked = on;
        FrameClock.Suspend(_root, on);
    }

    public void SetConversationVisible(bool visible)
    {
        if (_hasConversation == visible) return;
        _hasConversation = visible;
        _body.VerticalAlignment = visible ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        ResizeToContent();
    }

    /// <summary>Ajusta a janela ao conteúdo; devolve true quando o tamanho mudou.</summary>
    private bool ResizeToContent()
    {
        if (_resizing || _dragging || _disposing || _monitor is null) return false;
        _resizing = true;
        try
        {
            double scale = _monitor.Dpi / 96.0;
            // O apresentador pode reservar alguns pixels de moldura mesmo com o título oculto.
            var previous = AppWindow.Size;
            var client = AppWindow.ClientSize;
            int edgeX = Math.Max(0, previous.Width - client.Width);
            int edgeY = Math.Max(0, previous.Height - client.Height);
            int w = (int)Math.Ceiling((_width + FrameExtra) * scale) + edgeX;
            double contentHeight = _desiredHeight();
            if (contentHeight < 1) contentHeight = 160;
            // Cresce com a conversa até 2/3 da área de trabalho; daí em diante só a conversa rola e o campo continua inteiro.
            var work = _monitor.Work;
            int max = Math.Max(1, work.Height * 2 / 3);
            int h = Math.Clamp((int)Math.Ceiling((contentHeight + FrameExtra) * scale) + edgeY, 1, max);
            if (Math.Abs(h - previous.Height) <= 2) h = previous.Height;
            // A barra reserva a faixa superior do monitor. Recalcula ao carregar a seleção e ao crescer a conversa.
            var (x, y) = PromptPlacement.Position(work.Left, work.Top, work.Right, work.Bottom, w, h, _center, _dragged);
            var position = AppWindow.Position;
            bool resized = previous.Width != w || previous.Height != h;
            if (resized || position.X != x || position.Y != y)
            {
                AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
                SyncFrame();
            }
            return resized;
        }
        finally { _resizing = false; }
    }

    // O recorte, a sombra e o foco ficam imóveis. Só o conteúdo desliza durante a transição.
    // A geração impede que a saída anterior esconda o painel aberto novamente por atalho.
    private void Animate(bool opening)
    {
        int generation = _motion.Start(opening);
        bool animate = AnimationGate.Allowed && !ChatFluentSkin.IsHighContrast;
        var rest = new Vector3(0, -6, 0);
        void Complete()
        {
            if (_disposing || !_motion.Complete(generation)) return;
            if (!opening && !IsOpen) Cloak(true);
        }
        if (!animate || (opening && _cloaked))
        {
            _visual.StopAnimation("Translation");
            _visual.StopAnimation("Opacity");
            _visual.Properties.InsertVector3("Translation", animate ? rest : Vector3.Zero);
            _visual.Opacity = animate ? .60f : 1f;
            if (!animate) { Complete(); return; }
        }
        var compositor = _visual.Compositor;
        var ease = opening
            ? compositor.CreateCubicBezierEasingFunction(new(.16f, .72f), new(.28f, 1))
            : compositor.CreateCubicBezierEasingFunction(new(.32f, .02f), new(.72f, .55f));
        var duration = TimeSpan.FromMilliseconds(_motion.DurationMs);
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.Duration = duration;
        slide.StopBehavior = AnimationStopBehavior.LeaveCurrentValue;
        slide.InsertExpressionKeyFrame(0, "this.StartingValue");
        slide.InsertKeyFrame(1, opening ? Vector3.Zero : rest, ease);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Duration = duration;
        fade.StopBehavior = AnimationStopBehavior.LeaveCurrentValue;
        fade.InsertExpressionKeyFrame(0, "this.StartingValue");
        fade.InsertKeyFrame(1, opening ? 1f : .50f, ease);
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) => Complete();
        _visual.StartAnimation("Translation", slide);
        _visual.StartAnimation("Opacity", fade);
        batch.End();
        if (!opening)
        {
            // Em uma troca de monitor o compositor pode perder o lote. Não deixar a janela acima dos outros apps.
            var deadline = DispatcherQueue.CreateTimer();
            deadline.Interval = duration + TimeSpan.FromMilliseconds(70);
            deadline.IsRepeating = false;
            deadline.Tick += (_, _) => Complete();
            deadline.Start();
        }
    }

    public void Hide()
    {
        if (!IsOpen) return;
        IsOpen = false;
        _showToken++;
        _root.IsHitTestVisible = false;
        if (!_cloaked) Animate(opening: false);
        // Devolve o foco para onde estava (fechar com Esc/X); ao clicar fora, o foco já está na outra janela.
        if (GetForegroundWindow() == _hwnd && _returnFocusTo != IntPtr.Zero && IsWindow(_returnFocusTo))
            SetForegroundWindow(_returnFocusTo);
        Hidden?.Invoke();
    }
    public void DisposePanel() { _disposing = true; FrameClock.Detach(_root.XamlRoot); Close(); }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
}

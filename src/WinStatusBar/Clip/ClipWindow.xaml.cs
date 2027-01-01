#nullable disable
using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using WinStatusBar.Core.Clip;
using WinStatusBar.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace WinStatusBar.Clip;

public sealed partial class ClipWindow : Window
{
    readonly Store store;
    readonly ClipboardService clip;
    readonly IntPtr hwnd;
    readonly AppWindow appWin;
    readonly Native.SUBCLASSPROC subclass;
    readonly DispatcherQueueTimer clipDebounce, searchDebounce, emojiDebounce;
    readonly Dictionary<string, ClipVM> vms = new();
    readonly ClipWheel clipWheel = new();
    long focusRequest;
    bool panelVisible, suppressHide;
    ClipWindowId previous;
    bool sending;
    uint captureSequence;
    long captureEpoch;
    string tab = "clip";
    List<EmojiGroup> emojiGroups;

    public ClipWindow(Store s, ClipboardService c)
    {
        InitializeComponent();
        Title = global::WinStatusBar.Services.Localization.T("Windows Clipmanager");
        store = s; clip = c;
        ClipList.ItemsSource = cards;
        hwnd = WindowNative.GetWindowHandle(this);
        appWin = AppWindow;

        var p = OverlappedPresenter.Create();
        p.SetBorderAndTitleBar(false, false);
        p.IsAlwaysOnTop = true;
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false;
        appWin.SetPresenter(p);
        appWin.IsShownInSwitchers = false;
        appWin.Title = global::WinStatusBar.Services.Localization.T("Área de transferência · WinStatusBar");
        if (File.Exists(ClipHost.IconPath)) appWin.SetIcon(ClipHost.IconPath);
        appWin.Closing += (_, e) => { e.Cancel = true; HidePanel(); };
        Activated += OnActivated;

        // Monitor da area de transferencia (WM_CLIPBOARDUPDATE)
        clipDebounce = DispatcherQueue.CreateTimer();
        clipDebounce.Interval = TimeSpan.FromMilliseconds(150); clipDebounce.IsRepeating = false;
        clipDebounce.Tick += (_, _) => clip.RequestCapture(captureSequence, captureEpoch); // lê numa thread própria: um app lento não trava o painel
        subclass = SubclassProc;
        Native.SetWindowSubclass(hwnd, subclass, (UIntPtr)1, UIntPtr.Zero);
        Interop.Win32.EnforceChromeless(hwnd);
        InitializeShelf();
        if (!Native.AddClipboardFormatListener(hwnd)) Log.Write("AddClipboardFormatListener falhou");
        clip.Changed += HistoryChanged;
        clip.Captured += QueueName;
        Closed += (_, _) => { clip.Captured -= QueueName; clip.Changed -= HistoryChanged; StopNaming(); diskSearch?.Cancel(); store.Dispose(); };

        searchDebounce = DispatcherQueue.CreateTimer();
        searchDebounce.Interval = TimeSpan.FromMilliseconds(140); searchDebounce.IsRepeating = false;
        searchDebounce.Tick += (_, _) => RefreshClip(true);
        emojiDebounce = DispatcherQueue.CreateTimer();
        emojiDebounce.Interval = TimeSpan.FromMilliseconds(140); emojiDebounce.IsRepeating = false;
        emojiDebounce.Tick += (_, _) => RefreshEmoji();

        visibleTimer = DispatcherQueue.CreateTimer();
        visibleTimer.Interval = TimeSpan.FromMilliseconds(300);
        visibleTimer.Tick += Visible_Tick;
        Root.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width != e.PreviousSize.Width) ArrangeHeader();
        };
        ClipCategoryBar.SizeChanged += (_, _) => AlignFilterPill();
        // O painel trata a roda antes do ScrollViewer. Nas margens, só tratar o que ele não consumiu.
        ClipList.PointerWheelChanged += Bar_Wheel;
        ClipList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            ++focusRequest;
            clipWheel.Reset();
        }), true);
        Label(OtherFilters, Localization.T("Mais opções"));
        Label(FindButton, Localization.T("Pesquisar no histórico") + " (Ctrl+F)");
        Label(ClearButton, Localization.T("Limpar tudo"));
        Label(ResizeGrip, Localization.T("Ajustar altura"));
        Label(BackButton, Localization.T("Voltar"));
        PreviewPaste.Content = Localization.T("Colar");
        PreviewCopy.Content = Localization.T("Copiar");
        PreviewOpen.Content = Localization.T("Abrir link");
        UpdateKeepButton();
        // Borda de foco arredondada: o card mostra a propria borda quando o item da lista recebe o foco
        ClipList.GotFocus += (_, e) => SetKeyboardCard(e.OriginalSource is ListViewItem
            { FocusState: FocusState.Keyboard, Content: ClipVM vm } ? vm : null);
        ClipList.LostFocus += (_, _) => SetKeyboardCard(null);
        Root.PreviewKeyDown += Root_KeyDown;
        Root.CharacterReceived += Root_CharacterReceived;
        BuildEmojiChrome();
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => { if (emojiDirty) RefreshEmoji(); });
        // Folha de emojis pré-desenhados (instantâneos ao rolar): gera em segundo plano já na abertura da barra, na
        // escala do monitor; quando fica pronta, os itens trocam o texto pelo recorte da folha.
        EmojiAtlas.Changed += () => { foreach (var e in EmojiCatalog.All) e.RaiseDisplay(); };
        EnsureEmojiAtlas();
        Root.Loaded += (_, _) => { if (Root.XamlRoot is { } root) root.Changed += (_, _) => EnsureEmojiAtlas(); };
    }

    /// <summary>Escala da tela onde o painel está (refaz a folha se mudar para um monitor com outra escala).</summary>
    void EnsureEmojiAtlas()
    {
        double scale = Root.XamlRoot?.RasterizationScale is > 0 and var s ? s : Native.GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        EmojiAtlas.Ensure(EmojiCatalog.AllGlyphs(), scale);
    }

    IntPtr SubclassProc(IntPtr h, uint msg, IntPtr w, IntPtr l, UIntPtr id, UIntPtr data)
    {
        // O presenter pode recolocar bordas ao mostrar a janela. A área cliente ocupa a faixa inteira.
        if (msg == Interop.Win32.WM_NCCALCSIZE && w != IntPtr.Zero) return IntPtr.Zero;
        if (msg == Interop.Win32.WM_STYLECHANGING)
        {
            var result = Native.DefSubclassProc(h, msg, w, l);
            unsafe
            {
                var styles = (Interop.Win32.STYLESTRUCT*)l;
                if ((int)w == Interop.Win32.GWL_STYLE) styles->styleNew &= ~Interop.Win32.FrameStyles;
                if ((int)w == Interop.Win32.GWL_EXSTYLE) styles->styleNew = (styles->styleNew & ~Interop.Win32.FrameExStyles) | (uint)Interop.Win32.WS_EX_TOOLWINDOW;
            }
            return result;
        }
        if (msg == 0x031D)
        {
            clipDebounce.Stop();
            captureSequence = Native.GetClipboardSequenceNumber();
            captureEpoch = clip.Epoch;
            if (!clip.Paused) clipDebounce.Start();
        }
        if (msg == 0x0021 /* WM_MOUSEACTIVATE */ && panelVisible && tab == "clip" && keepOpen && !suppressHide)
            TrackTarget(Native.GetForegroundWindow());
        // MoveAndResize já passa pixels do monitor de destino, inclusive com o painel oculto.
        // Manter o SIZE pendente evita que WM_DPICHANGED sugira o mesmo ajuste uma segunda vez.
        if (msg == Interop.Win32.WM_GETDPISCALEDSIZE && l != IntPtr.Zero)
        {
            unsafe
            {
                var pending = (Interop.Win32.SIZE*)l;
                if (bounds.KeepPendingSize(monitorDpi, (uint)w, pending->cx, pending->cy)) return (IntPtr)1;
            }
        }
        if (msg is Interop.Win32.WM_DISPLAYCHANGE or Interop.Win32.WM_SETTINGCHANGE or Interop.Win32.WM_DPICHANGED && panelVisible)
            DispatcherQueue.TryEnqueue(() => { if (panelVisible) Place(); });
        return Native.DefSubclassProc(h, msg, w, l);
    }

    // ================================================================== barra na borda inferior
    readonly DispatcherQueueTimer visibleTimer;
    bool keepOpen = true;
    long presentation;
    double preferredHeight = ClipBarLayout.DefaultHeight;
    Native.POINT monitorPoint;
    uint monitorDpi = 96;
    int lastHeight, gripStartY, gripStartHeight;
    DateTime lastTimeUpdate;
    ClipVM previewItem, keyboardCard;

    public string TogglePanel(string which, PointInt32? anchor = null)
    {
        if (suppressHide) return "diálogo aberto";
        if (panelVisible && which == tab) { HidePanel(); return "fechou"; }
        bool was = panelVisible;
        ShowPanel(which, anchor);
        return was ? "trouxe para a frente" : "abriu";
    }

    public void ShowPanel(string which, PointInt32? anchor = null)
    {
        if (suppressHide) return;
        Root.RequestedTheme = App.IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
        var fg = PasteTarget(Native.GetForegroundWindow());
        if (fg != hwnd) previous = Native.Identify(fg);
        monitorPoint = anchor is { } a ? new Native.POINT { X = a.X, Y = a.Y } : Native.CaretOrCursor(previous.Handle);
        Place();
        bool opening = !panelVisible;
        long current = ++presentation;
        if (opening)
        {
            RestoreHome();
            if (EmojiSearch.Text.Length > 0) { EmojiSearch.Text = ""; emojiDirty = true; }
        }
        if (!homePrepared || which != tab || which != "clip" || clipDirty) SelectTab(which);
        panelVisible = true;
        Shelf.IsHitTestVisible = true;
        if (opening) RevealShelf();
        if (Native.GetForegroundWindow() != hwnd) Activate();
        if (Native.GetForegroundWindow() != hwnd) Native.SetForegroundWindow(hwnd);
        EnsureShown(current);
        visibleTimer.Start();
        FocusFirst(anchor == null);
        if (opening && which == "clip")
        {
            GoToStart();
            ResetAfterLayout();
        }
    }

    // O Windows pode recusar a primeira troca de foco. Nunca disputar o foco se o usuário já voltou ao destino.
    async void EnsureShown(long current)
    {
        if (Native.GetForegroundWindow() == hwnd) return;
        await Task.Delay(90);
        if (current != presentation || !panelVisible || Native.GetForegroundWindow() == hwnd) return;
        Native.keybd_event(0xE8, 0, 0, UIntPtr.Zero);
        Native.keybd_event(0xE8, 0, 2, UIntPtr.Zero);
        Native.SetForegroundWindow(hwnd);
    }

    public void HidePanel()
    {
        if (!panelVisible) return;
        CloseName(false);
        panelVisible = false;
        diskSearch?.Cancel();
        SetKeyboardCard(null);
        ++presentation;
        visibleTimer.Stop();
        searchDebounce.Stop();
        emojiDebounce.Stop();
        Shelf.IsHitTestVisible = false;
        AnimateShelf(false);
    }

    void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (!panelVisible || suppressHide || e.WindowActivationState != WindowActivationState.Deactivated) return;
        ++presentation;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!panelVisible || suppressHide) return;
            var fg = Native.GetForegroundWindow();
            if (fg == hwnd || Native.GetAncestor(fg, 3) == hwnd) return;
            if (keepOpen && tab == "clip") TrackTarget(fg);
            else HidePanel();
        });
    }

    // O clique no atalho pode ativar a barra superior antes de chegar ao botão.
    IntPtr PasteTarget(IntPtr window)
    {
        if (window == hwnd || window == IntPtr.Zero) return window;
        foreach (var bar in App.Current.Bars)
        {
            if (WindowNative.GetWindowHandle(bar) != window) continue;
            var previous = bar.AppBar?.PreviousWindow ?? IntPtr.Zero;
            return previous != hwnd && Native.IsWindow(previous) ? previous : IntPtr.Zero;
        }
        return window;
    }

    void TrackTarget(IntPtr target)
    {
        target = PasteTarget(target);
        if (target == hwnd || target == IntPtr.Zero || target == previous.Handle || Native.GetAncestor(target, 3) == hwnd) return;
        previous = Native.Identify(target);
    }

    void Visible_Tick(DispatcherQueueTimer sender, object args)
    {
        if (!panelVisible || tab != "clip" || suppressHide) return;
        if (keepOpen) TrackTarget(Native.GetForegroundWindow());
        if ((DateTime.Now - lastTimeUpdate).TotalSeconds < 20) return;
        lastTimeUpdate = DateTime.Now;
        foreach (var card in RealizedCards()) ((ClipVM)card.Content).RefreshMetadata();
    }

    void Place()
    {
        var monitor = Native.MonitorFromPoint(monitorPoint, 2);
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(monitor, ref mi)) return;
        Native.GetDpiForMonitor(monitor, 0, out monitorDpi, out _);
        if (monitorDpi == 0) monitorDpi = 96;
        var work = mi.rcWork;
        var rect = ClipBarLayout.Fit(work.Left, work.Top, work.Right, work.Bottom, monitorDpi, preferredHeight);
        lastHeight = rect.Height;
        PositionShelf(rect);
    }

    void Grip_Started(object sender, DragStartedEventArgs e)
    {
        Native.GetCursorPos(out var cursor);
        gripStartY = cursor.Y;
        gripStartHeight = lastHeight;
    }

    void Grip_Delta(object sender, DragDeltaEventArgs e)
    {
        if (!Native.GetCursorPos(out var cursor)) return;
        preferredHeight = (gripStartHeight + gripStartY - cursor.Y) * 96d / monitorDpi;
        Place();
    }

    void FocusFirst(bool keyboard = false)
    {
        long request = ++focusRequest, session = presentation;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            // Uma interação já ocorrida após abrir o painel tem precedência sobre o foco inicial.
            if (request != focusRequest || session != presentation) return;
            if (!panelVisible || previewItem != null || editing != null || Native.GetForegroundWindow() != hwnd) return;
            if (tab == "emoji") { EmojiSearch.Focus(FocusState.Programmatic); return; }
            if (!searching) FocusFirstCard(keyboard);
        });
    }

    void SelectTab(string which)
    {
        CloseName(false);
        bool emoji = which == "emoji";
        bool switched = tab != which && panelVisible;
        tab = which;
        ClosePreview();
        EmojiView.Visibility = EmojiTools.Visibility = emoji ? Visibility.Visible : Visibility.Collapsed;
        EmojiCategoryBar.Visibility = emoji && EmojiSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Filters.Visibility = ClearButton.Visibility = KeepButton.Visibility = emoji ? Visibility.Collapsed : Visibility.Visible;
        ModeIcon.Glyph = emoji ? "\uE77F" : "\uE76E";
        Label(ModeButton, emoji ? Localization.T("Área de transferência") + " (Win+V)" : Localization.T("Emoji") + " (Win+.)");
        ArrangeHeader();
        if (emoji) { if (emojiDirty) RefreshEmoji(); }
        else if (clipDirty) RefreshClip(false);
        if (switched) ++presentation;
        if (switched) ClipMotion.Slide(emoji ? EmojiView : ClipView, emoji ? 28 : -28, 0, 185, true);
    }

    bool clipDirty = true, emojiDirty = true;
    bool homePrepared, prepareQueued;

    void RestoreHome()
    {
        if (searching || ClipSearch.Text.Length != 0 || clipFilter != "all")
        {
            clipFilter = "all";
            SetSearch(false);
            clipDirty = true;
        }
    }

    void HistoryChanged()
    {
        clipDirty = true;
        if (panelVisible && tab == "clip") RefreshClip(false);
        else ScheduleHome();
    }

    // Preparar a faixa visível antes do atalho, inclusive após uma cópia com o painel fechado.
    // A árvore não é desmontada entre exibições. Não fazer layout durante a transição de saída.
    void ScheduleHome()
    {
        if (prepareQueued || panelVisible || appWin.IsVisible || !store.Loaded) return;
        prepareQueued = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            prepareQueued = false;
            if (panelVisible || appWin.IsVisible || !ClipHost.Options.ClipboardEnabled) return;
            try
            {
                if (!homePrepared)
                {
                    Root.RequestedTheme = App.IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
                    Native.GetCursorPos(out monitorPoint);
                    Place();
                }
                RestoreHome();
                if (!homePrepared || tab != "clip") SelectTab("clip");
                else if (clipDirty) RefreshClip(false);
                GoToStart();
                homePrepared = true;
            }
            catch { clipDirty = true; Log.Write("Não foi possível preparar o painel em segundo plano."); }
        });
    }

    void GoToStart()
    {
        EndWheelGesture();
        var scroll = FindChild<ScrollViewer>(ClipList);
        if (scroll?.HorizontalOffset > .5) scroll.ChangeView(0, null, null, true);
    }

    // O ItemsStackPanel pode recolocar a âncora da categoria anterior ao medir os cartões.
    // Corrigir só após essa passagem, fora do layout, se não houve clique, roda ou tecla.
    void ResetAfterLayout()
    {
        long request = focusRequest, session = presentation;
        ClipList.LayoutUpdated += AfterLayout;
        void AfterLayout(object sender, object args)
        {
            ClipList.LayoutUpdated -= AfterLayout;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (request != focusRequest || session != presentation || !panelVisible || tab != "clip") return;
                GoToStart();
            });
        }
    }

    public void Invalidate()
    {
        var ids = store.Items.Select(i => i.Id).ToHashSet();
        foreach (var id in vms.Keys.Where(k => !ids.Contains(k)).ToList()) vms.Remove(id);
        if (previewItem != null && !ids.Contains(previewItem.Item.Id)) ClosePreview();
        if (editing != null && !ids.Contains(editing.Item.Id)) CloseName(false);
        HistoryChanged();
    }

    static void Label(DependencyObject control, string text)
    {
        ToolTipService.SetToolTip(control, text);
        AutomationProperties.SetName(control, text);
    }

    void Close_Click(object sender, RoutedEventArgs e) => HidePanel();
    void Mode_Click(object sender, RoutedEventArgs e)
    {
        SelectTab(tab == "clip" ? "emoji" : "clip");
        FocusFirst();
    }

    void Keep_Click(object sender, RoutedEventArgs e) { keepOpen = !keepOpen; UpdateKeepButton(); }
    void UpdateKeepButton()
    {
        KeepIcon.Glyph = keepOpen ? "\uE77A" : "\uE718";
        Label(KeepButton, Localization.T(keepOpen ? "Fechar ao clicar fora" : "Manter a barra aberta"));
    }

    bool searching;
    void ArrangeHeader()
    {
        bool emoji = tab == "emoji";
        bool narrow = Root.ActualWidth < 860;
        double right = emoji ? 76 : 152;
        double left = emoji ? 240 : searching ? 220 : 40;
        if (!narrow) left = right = Math.Max(left, right);
        else if (searching || emoji) left = Math.Min(left, Math.Max(90, Root.ActualWidth - right - 120));
        LeftSlot.Width = new GridLength(left);
        RightSlot.Width = new GridLength(right);
        if (!emoji) FitFilters();
        FindButton.Visibility = !emoji && !searching ? Visibility.Visible : Visibility.Collapsed;
        ClipSearch.Visibility = !emoji && searching ? Visibility.Visible : Visibility.Collapsed;
    }

    void Find_Click(object sender, RoutedEventArgs e) => SetSearch(true);
    void SetSearch(bool open)
    {
        searching = open;
        if (!open) { searchDebounce.Stop(); ClipSearch.Text = ""; }
        ArrangeHeader();
        if (open)
        {
            ClosePreview();
            ClipSearch.Focus(FocusState.Programmatic);
            ClipMotion.Slide(ClipSearch, -16, 0, 180, true);
        }
    }

    // ================================================================== teclado
    void SetKeyboardCard(ClipVM next)
    {
        if (keyboardCard == next) return;
        if (keyboardCard != null) keyboardCard.Focused = false;
        keyboardCard = next;
        if (next != null) next.Focused = true;
    }

    void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (editing != null)
        {
            if (e.Key == VirtualKey.Escape) { e.Handled = true; CloseName(); }
            else if (e.Key == VirtualKey.Enter && FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox)
            { e.Handled = true; SaveName_Click(null, null); }
            return;
        }
        if (suppressHide || !panelVisible) return;
        ++focusRequest;
        EndWheelGesture();
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (e.Key == VirtualKey.Escape)
        {
            if (previewItem != null) Back_Click(null, null);
            else if (searching && tab == "clip") { SetSearch(false); RefreshClip(true); FocusFirst(); }
            else HidePanel();
            e.Handled = true;
            return;
        }
        if (tab != "clip") return;
        if (ctrl && e.Key == VirtualKey.F) { SetSearch(true); e.Handled = true; return; }
        if (FocusManager.GetFocusedElement(Content.XamlRoot) is not ListViewItem { Content: ClipVM vm } li) return;
        if (ctrl && e.Key == VirtualKey.P) TogglePin(vm);
        else if (e.Key == VirtualKey.F2) EditName(vm);
        else if (ctrl && e.Key == VirtualKey.C) _ = Choose(vm.Item, false, false);
        else if (e.Key == VirtualKey.Delete) DeleteItem(vm.Item);
        else if (e.Key == VirtualKey.Space) ShowPreview(vm);
        else if (IsShift() && e.Key == VirtualKey.F10) ShowItemMenu(vm, li);
        else return;
        e.Handled = true;
    }

    void Root_CharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (editing != null || suppressHide || !panelVisible || previewItem != null || char.IsControl(e.Character) || e.Character == ' ') return;
        if (FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox) return;
        if (tab == "clip") SetSearch(true);
        var box = tab == "emoji" ? EmojiSearch : ClipSearch;
        box.Text += e.Character;
        box.Focus(FocusState.Programmatic);
        if (FindChild<TextBox>(box) is TextBox tb) tb.SelectionStart = tb.Text.Length;
        var timer = tab == "emoji" ? emojiDebounce : searchDebounce;
        timer.Stop(); timer.Start();
        e.Handled = true;
    }

    async void ClipSearch_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        var key = e.Key;
        if (key is not (VirtualKey.Down or VirtualKey.Enter)) return;
        e.Handled = true;
        searchDebounce.Stop();
        bool plain = IsShift();
        if (!await LoadCards(true) || !panelVisible || !searching) return;
        if (key == VirtualKey.Down) FocusFirstCard(true);
        else if (ClipList.Items.FirstOrDefault() is ClipVM first) _ = Choose(first.Item, plain, true);
    }

    void FocusFirstCard(bool keyboard)
    {
        if (ClipList.Items.Count == 0)
        {
            if (searching) ClipSearch.Focus(FocusState.Programmatic);
            else FindButton.Focus(FocusState.Programmatic);
            return;
        }
        var focus = keyboard ? FocusState.Keyboard : FocusState.Programmatic;
        if (ClipList.ContainerFromIndex(0) is ListViewItem li) li.Focus(focus);
        else ClipList.Focus(focus);
    }

    static bool IsShift() => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    static T FindChild<T>(DependencyObject d) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            var r = FindChild<T>(c);
            if (r != null) return r;
        }
        return null;
    }

    // ================================================================== historico
    void ClipSearch_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return; // limpezas feitas pelo codigo nao recarregam
        searchDebounce.Stop(); searchDebounce.Start();
    }

    string clipFilter = "all";

    // Filtros principais estáveis, mesmo antes da primeira cópia. Tipos extras aparecem conforme o histórico.
    Button activeFilter;
    bool movePill;
    void AlignFilterPill()
    {
        if (activeFilter == null || activeFilter.ActualWidth < 1 || !activeFilter.IsLoaded) return;
        double x = activeFilter.ActualOffset.X;
        float distance = (float)(Canvas.GetLeft(FilterPill) - x);
        float ratio = (float)(FilterPill.ActualWidth / activeFilter.ActualWidth);
        FilterPill.Width = activeFilter.ActualWidth;
        Canvas.SetLeft(FilterPill, x);
        if (movePill && ratio > 0) ClipMotion.MoveFilter(FilterPill, distance, ratio);
        movePill = false;
    }

    Dictionary<string, int> lastCounts;
    void BuildClipCategoryBar()
    {
        var counts = ClipSections.Count(store.Items.Select(Category.Section));
        string[] primary = ["all", "link", "text", "file", "image", "pinned"];
        if (!primary.Contains(clipFilter) && counts.GetValueOrDefault(clipFilter) == 0) clipFilter = "all";
        // Com todas as categorias à vista, trocar de aba só move o realce.
        // No menu de excedentes, a seleção pode mudar quais botões cabem na faixa.
        if (activeFilter != null && ((string)activeFilter.Tag == clipFilter || OtherFilters.Visibility == Visibility.Collapsed) &&
            lastCounts.Count == counts.Count && lastCounts.Keys.All(counts.ContainsKey))
        {
            foreach (var button in ClipCategoryBar.Children.OfType<Button>())
            {
                string key = (string)button.Tag;
                if (key == clipFilter && button != activeFilter)
                {
                    activeFilter.ClearValue(Control.ForegroundProperty);
                    activeFilter = button;
                    button.Foreground = (Brush)Root.Resources["FilterText"];
                    AlignFilterPill();
                }
                if (lastCounts.GetValueOrDefault(key) == counts.GetValueOrDefault(key)) continue;
                var label = (TextBlock)((StackPanel)button.Content).Children[1];
                Label(button, $"{label.Text} ({counts.GetValueOrDefault(key):N0})");
            }
            lastCounts = counts;
            return;
        }
        lastCounts = counts;
        activeFilter = null;
        ClipCategoryBar.Children.Clear();
        foreach (var item in Category.Filters.Where(f => primary.Contains(f.Key) || counts.ContainsKey(f.Key))
                     .OrderBy(f => f.Key switch { "all" => 0, "pinned" => 1, _ => 2 })
                     .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var key = item.Key;
            uint color = key switch { "link" => 0xFA3951, "text" => 0xFFB700, "file" => 0x00C784, "image" => 0x7889EE, _ => item.Rgb };
            AddFilter(key, key == "all" ? Localization.T("Área de transferência") : item.Name,
                key == "all" ? "\uE77F" : item.Glyph, color, counts.GetValueOrDefault(key));
        }
        FitFilters();
    }

    // Mantém filtros inteiros e o selecionado à vista, inclusive com pesquisa e escala alta.
    void FitFilters()
    {
        if (activeFilter == null || Root.ActualWidth < 1) return;
        double width = Math.Max(0, Root.ActualWidth - 36 - LeftSlot.Width.Value - RightSlot.Width.Value);
        var buttons = ClipCategoryBar.Children.OfType<Button>().ToList();
        foreach (var b in buttons)
        {
            b.MaxWidth = double.PositiveInfinity;
            b.Visibility = Visibility.Visible;
            b.Measure(new Windows.Foundation.Size(double.PositiveInfinity, 28));
        }
        double total = buttons.Sum(b => b.DesiredSize.Width + ClipCategoryBar.Spacing);
        bool overflow = total > width;
        OtherFilters.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
        if (!overflow) return;
        width = Math.Max(1, width - 40);
        activeFilter.MaxWidth = width;
        double available = width - activeFilter.DesiredSize.Width - ClipCategoryBar.Spacing;
        foreach (var b in buttons)
        {
            if (b == activeFilter) continue;
            double needed = b.DesiredSize.Width + ClipCategoryBar.Spacing;
            if (available >= needed) available -= needed;
            else b.Visibility = Visibility.Collapsed;
        }
    }

    void OtherFilters_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        foreach (var b in ClipCategoryBar.Children.OfType<Button>().Where(b => b.Visibility == Visibility.Collapsed))
        {
            var option = new MenuFlyoutItem { Text = AutomationProperties.GetName(b) };
            option.Click += (_, _) => SelectFilter((string)b.Tag);
            menu.Items.Add(option);
        }
        menu.ShowAt(OtherFilters);
    }

    void SelectFilter(string key)
    {
        ClosePreview();
        if (clipFilter == key) return;
        bool reverse = false;
        foreach (var button in ClipCategoryBar.Children.OfType<Button>())
        {
            if (button == activeFilter) break;
            if ((string)button.Tag == key) { reverse = true; break; }
        }
        movePill = true;
        clipFilter = key;
        RefreshClip(true);
        ClipMotion.Slide(ClipList, reverse ? -26 : 26, 0, 190, true);
    }

    void AddFilter(string key, string name, string glyph, uint rgb, int count)
    {
        bool selected = key == clipFilter;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (rgb != 0)
        {
            var color = Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            row.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8, Height = 8, Fill = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center
            });
        }
        else
        {
            var icon = new FontIcon { Glyph = glyph, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(icon);
        }
        row.Children.Add(new TextBlock { Text = name, FontSize = 12, MaxWidth = 164, TextTrimming = TextTrimming.CharacterEllipsis });
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var b = new Button
        {
            Content = row, Tag = key, Padding = new Thickness(12, 0, 12, 0), Height = 28, MinHeight = 0,
            BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(14),
            Background = transparent
        };
        if (selected)
        {
            activeFilter = b;
            b.Foreground = (Brush)Root.Resources["FilterText"];
        }
        b.Loaded += (sender, _) => { if ((Button)sender == activeFilter) AlignFilterPill(); };
        b.SizeChanged += (sender, _) => { if ((Button)sender == activeFilter) AlignFilterPill(); };
        Label(b, $"{name} ({count:N0})");
        b.Click += (_, _) => SelectFilter(key);
        ClipCategoryBar.Children.Add(b);
    }

    /// <summary>
    /// Barra de icones (filtros e categorias de emoji): botoes do WinUI distribuidos na largura toda,
    /// icones monocromaticos, realce arredondado ao passar o mouse e pilula de destaque no selecionado.
    /// </summary>
    void BuildIconBar(Grid bar, IEnumerable<(string Key, string Glyph, string Font, string Tip)> items, string selected, Action<string> onSelect)
    {
        bar.Children.Clear();
        bar.ColumnDefinitions.Clear();
        var accent = new SolidColorBrush(AccentColor());
        int col = 0;
        foreach (var (key, glyph, font, tip) in items)
        {
            bool sel = key == selected;
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var icon = new FontIcon { Glyph = glyph, FontSize = 16, Opacity = sel ? 1 : 0.72 };
            if (font != null) icon.FontFamily = new FontFamily(font);
            var pill = new Microsoft.UI.Xaml.Shapes.Rectangle
            {
                Width = 16, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = accent,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2),
                Visibility = sel ? Visibility.Visible : Visibility.Collapsed,
            };
            var content = new Grid { Height = 36 };
            content.Children.Add(icon);
            content.Children.Add(pill);
            var b = new Button
            {
                Content = content, Tag = key, Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                CornerRadius = new CornerRadius(4),
            };
            ToolTipService.SetToolTip(b, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, tip);
            b.Click += (s, _) => onSelect((string)((Button)s).Tag);
            Grid.SetColumn(b, col++);
            bar.Children.Add(b);
        }
    }

    /// <summary>Cor de destaque do Windows na variacao que o WinUI usa para o tema atual.</summary>
    Windows.UI.Color AccentColor()
    {
        var ui = new Windows.UI.ViewManagement.UISettings();
        bool dark = Root.ActualTheme == ElementTheme.Dark;
        return ui.GetColorValue(dark ? Windows.UI.ViewManagement.UIColorType.AccentLight2 : Windows.UI.ViewManagement.UIColorType.AccentDark1);
    }

    IEnumerable<ListViewItem> RealizedCards()
        => ClipList.ItemsPanelRoot?.Children.OfType<ListViewItem>().Where(i => i.Content is ClipVM) ?? [];


    // O painel virtualizado conserva a origem e os contêineres entre aberturas. Uma mudança
    // completa de seção emite um Reset, sem destacar e reanexar a lista ao WinUI.
    sealed class CardList : ObservableCollection<ClipVM>
    {
        public void Show(IReadOnlyList<ClipVM> next)
        {
            if (ClipBarChanges.Apply(this, next)) return;
            Items.Clear();
            foreach (var item in next) Items.Add(item);
            OnPropertyChanged(new(nameof(Count)));
            OnPropertyChanged(new("Item[]"));
            OnCollectionChanged(new(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
        }
    }

    readonly CardList cards = new();
    CancellationTokenSource diskSearch;

    void RefreshClip(bool resetScroll) => _ = LoadCards(resetScroll);

    async Task<bool> LoadCards(bool resetScroll)
    {
        diskSearch?.Cancel();
        if (resetScroll) { ++focusRequest; EndWheelGesture(); }
        string q = ClipSearch.Text.Trim();
        if (q.Length == 0) { ApplyCards(resetScroll, q, null); return true; }

        using var request = new CancellationTokenSource();
        diskSearch = request;
        long interaction = focusRequest;
        var snapshot = store.Items.ToArray();
        try
        {
            // A busca no corpo dos itens não compete com teclado, rolagem ou animação.
            var matches = await Task.Run(() => q.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(t => t, t => store.Search(t, snapshot, request.Token), StringComparer.OrdinalIgnoreCase),
                request.Token);
            if (request.IsCancellationRequested || q != ClipSearch.Text.Trim() || !panelVisible || tab != "clip") return false;
            ApplyCards(resetScroll && interaction == focusRequest, q, matches);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch { Log.Write("Não foi possível pesquisar os cartões."); return false; }
        finally { if (diskSearch == request) diskSearch = null; }
    }

    void ApplyCards(bool resetScroll, string q, Dictionary<string, HashSet<string>> matches)
    {
        clipDirty = false;
        BuildClipCategoryBar();
        var list = new List<ClipVM>(store.Items.Count);
        foreach (var it in store.Items)
        {
            if (!ClipSections.Includes(clipFilter, Category.Section(it)) || !Match(it, q, matches)) continue;
            if (!vms.TryGetValue(it.Id, out var vm)) vms[it.Id] = vm = new ClipVM(it);
            list.Add(vm);
        }
        if (resetScroll || (keyboardCard != null && !list.Contains(keyboardCard))) SetKeyboardCard(null);
        if (resetScroll) GoToStart();
        cards.Show(list);
        if (resetScroll && panelVisible) ResetAfterLayout();
        // ItemsStackPanel conserva a posição durante inserções. Forçar UpdateLayout ou
        // ScrollIntoView durante a geração dos contêineres invalida a âncora no WinUI.
        if (panelVisible && ClipList.IsLoaded)
            foreach (var card in RealizedCards()) ((ClipVM)card.Content).RefreshMetadata();
        bool empty = list.Count == 0;
        ClipEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (!store.Loaded && ClipHost.RetryingHistory)
        {
            ClipEmptyTitle.Text = global::WinStatusBar.Services.Localization.T("Histórico temporariamente indisponível");
            ClipEmptyText.Text = global::WinStatusBar.Services.Localization.T("A barra tentará carregar o histórico novamente em instantes.");
            return;
        }
        ClipEmptyTitle.Text = !store.Loaded ? global::WinStatusBar.Services.Localization.T("Carregando histórico…") : store.Items.Count == 0 ? global::WinStatusBar.Services.Localization.T("Seu histórico está vazio") : global::WinStatusBar.Services.Localization.T("Nenhum resultado");
        ClipEmptyText.Text = !store.Loaded ? global::WinStatusBar.Services.Localization.T("Os itens aparecem aqui em instantes.") : store.Items.Count == 0 ? global::WinStatusBar.Services.Localization.T("Copie algo e ele aparecerá aqui — salvo para sempre.") : global::WinStatusBar.Services.Localization.T("Tente outra pesquisa ou categoria.");
    }

    static bool Match(ClipItem it, string q, Dictionary<string, HashSet<string>> matches = null)
    {
        if (q.Length == 0) return true;
        foreach (var term in q.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string tl = EmojiCatalog.Normalize(term);
            bool kind = (tl == "imagem" && it.Kind == "image") || (tl == "link" && it.Kind == "link") ||
                        (tl == "arquivo" && it.Kind == "files") || (tl.StartsWith("fixad") && it.Pinned);
            bool cat = tl.Length >= 3 && EmojiCatalog.Normalize(Category.Of(it).Name).StartsWith(tl);
            bool hit = kind || cat
                || ((it.Name.Length > 0 || it.AutoName.Length > 0) && EmojiCatalog.Normalize(it.Name.Length > 0 ? it.Name : it.AutoName).Contains(tl))
                || (matches != null ? matches[term].Contains(it.Id) : it.Text?.Contains(term, StringComparison.OrdinalIgnoreCase) == true)
                || (it.Source?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false);
            if (!hit) return false;
        }
        return true;
    }

    ScrollViewer wheelViewer;
    void EndWheelGesture()
    {
        clipWheel.Reset();
        if (wheelViewer == null) return;
        wheelViewer.BringIntoViewOnFocusChange = true;
        wheelViewer = null;
    }

    void Bar_Wheel(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled) return;
        var pointer = e.GetCurrentPoint(Root).Properties;
        if (pointer.MouseWheelDelta == 0) return;
        ++focusRequest;
        var scroll = FindChild<ScrollViewer>(ClipList);
        if (scroll == null || scroll.ScrollableWidth <= 0) return;
        // A reativação da janela não deve revelar o primeiro cartão que recebeu o foco ao abrir.
        wheelViewer = scroll;
        scroll.BringIntoViewOnFocusChange = false;
        if (pointer.IsHorizontalMouseWheel) { clipWheel.Reset(); return; }
        double step = Math.Max(60, ClipList.ActualHeight - 10);
        double x = clipWheel.Advance(scroll.HorizontalOffset, scroll.ScrollableWidth, step,
            pointer.MouseWheelDelta, Environment.TickCount64);
        scroll.ChangeView(x, null, null, !Views.AnimationGate.Allowed);
        e.Handled = true;
    }

    static void Hover(object sender, bool show, bool pressed = false, bool reset = false)
    {
        if (sender is Viewbox box && box.FindName("QuickTools") is UIElement tools)
            ClipMotion.Hover(box, tools, show, pressed, reset);
    }
    void Card_Entered(object sender, PointerRoutedEventArgs e) => Hover(sender, true);
    void Card_Exited(object sender, PointerRoutedEventArgs e) => Hover(sender, false);
    void Card_Pressed(object sender, PointerRoutedEventArgs e) => Hover(sender, true, true);
    void Card_Unloaded(object sender, RoutedEventArgs e) => Hover(sender, false, reset: true);

    void Card_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: ClipVM vm } card)
        {
            ShowItemMenu(vm, card);
            args.Handled = true;
        }
    }

    void Copy_Click(object sender, RoutedEventArgs e) => _ = Choose(((ClipVM)((Button)sender).DataContext).Item, false, false);
    void Pin_Click(object sender, RoutedEventArgs e) => TogglePin((ClipVM)((Button)sender).DataContext);
    void Delete_Click(object sender, RoutedEventArgs e) => DeleteItem(((ClipVM)((Button)sender).DataContext).Item);

    async void ShowPreview(ClipVM vm)
    {
        previewItem = vm;
        PreviewTitle.Text = vm.DisplayName;
        PreviewTitle.Visibility = vm.NameVisibility;
        PreviewPicture.Source = null;
        PreviewOpen.Visibility = vm.Item.Kind == "link" ? Visibility.Visible : Visibility.Collapsed;
        PreviewContent.Text = "";
        PreviewContent.Visibility = vm.ImageVisibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        ClipView.Visibility = Visibility.Collapsed;
        Preview.Visibility = Visibility.Visible;
        BackButton.Focus(FocusState.Programmatic);
        ClipMotion.Slide(Preview, 0, 16, 180, true);
        try
        {
            if (vm.ImageVisibility != Visibility.Visible)
            {
                var content = await Task.Run(() =>
                {
                    var it = store.ReadFull(vm.Item);
                    if (it.Kind == "link")
                    {
                        var link = ClipLink.From(it.Text, it.Html);
                        return $"{link.Title}\n{link.Address}";
                    }
                    string text = it.Text ?? "";
                    return SecretMask.Preview(text, 100_000) + (text.Length > 100_000 ? "…" : "");
                });
                if (previewItem == vm) PreviewContent.Text = content;
                return;
            }
            using var stream = await Task.Run(() => File.OpenRead(vm.Item.Kind == "image" ? store.ImagePath(vm.Item) : Store.ResolveFile(vm.Item, 0)));
            if (previewItem != vm) return;
            var picture = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelHeight = Math.Max(256, lastHeight) };
            await picture.SetSourceAsync(stream.AsRandomAccessStream());
            if (previewItem == vm) PreviewPicture.Source = picture;
        }
        catch
        {
            if (previewItem != vm) return;
            PreviewContent.Text = Localization.T("Arquivos não encontrados");
            PreviewContent.Visibility = Visibility.Visible;
        }
    }

    void ClosePreview()
    {
        previewItem = null;
        PreviewTitle.Text = "";
        Preview.Visibility = Visibility.Collapsed;
        PreviewContent.Text = "";
        PreviewPicture.Source = null;
        ClipView.Visibility = tab == "clip" ? Visibility.Visible : Visibility.Collapsed;
    }
    void Back_Click(object sender, RoutedEventArgs e)
    {
        var vm = previewItem;
        ClosePreview();
        if (vm != null && ClipList.ContainerFromItem(vm) is ListViewItem li) li.Focus(FocusState.Keyboard);
        ClipMotion.Slide(ClipView, 0, -12, 160, true);
    }
    void PreviewPaste_Click(object sender, RoutedEventArgs e) { if (previewItem != null) _ = Choose(previewItem.Item, IsShift(), true); }
    void PreviewCopy_Click(object sender, RoutedEventArgs e) { if (previewItem != null) _ = Choose(previewItem.Item, false, false); }
    void PreviewOpen_Click(object sender, RoutedEventArgs e) { if (previewItem?.Item.Kind == "link") OpenLink(previewItem.Item); }

    async void OpenLink(ClipItem item)
    {
        string link;
        try { link = (await Task.Run(() => store.ReadFull(item))).Text.Trim(); }
        catch { return; }
        if (!store.Items.Contains(item)) return;
        if (link.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) link = "https://" + link;
        if (Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "ftp" or "mailto")
            Open(uri.AbsoluteUri);
    }

    void ClipList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ClipVM vm) _ = Choose(vm.Item, IsShift(), true);
    }

    async Task RecordUse(ClipItem item)
    {
        // O salvamento de um item com formatação pode ser demorado. Aguardar a saída inteira,
        // inclusive se for interrompida por outra abertura, sem reter o texto copiado.
        var use = DateTime.Now;
        ++item.Revision; // Proteger a recópia mesmo durante a animação de saída.
        while (shelfMotion.Active) await Task.Delay(50);
        if (!store.Items.Contains(item) || item.LastUsed > use) return;
        try { clip.Bump(item); }
        catch { Log.Write("Falha ao registrar o uso do cartão."); }
    }

    async Task Choose(ClipItem it, bool plain, bool paste)
    {
        if (sending || !panelVisible || !store.Items.Contains(it)) return;
        sending = true;
        var target = previous;
        long session = presentation;
        bool Active() => panelVisible && session == presentation && previous == target && store.Items.Contains(it);
        try
        {
            var receipt = await clip.PutAsync(it, plain, Active);
            if (receipt == null || !Active()) return;
            bool automatic = paste && ClipHost.Options.ClipboardAutoPaste && target.Known &&
                !Native.IsShellWindow(target.Handle) && !Native.IsElevatedAboveUs(target.Handle) &&
                target == Native.Identify(target.Handle) && receipt.Value.Matches(Native.ReadClipboardStamp());
            // Enquanto o painel ainda tem o foco, o Windows pode devolvê-lo ao destino.
            bool focused = automatic && (Native.GetForegroundWindow() == target.Handle || Native.SetForegroundWindow(target.Handle));
            HidePanel();
            _ = RecordUse(it);
            if (!focused) return;
            var send = new ClipSend(presentation, target, receipt);
            for (int i = 0; i < 20 && Native.GetForegroundWindow() != target.Handle; i++)
            {
                var fg = Native.GetForegroundWindow();
                if (presentation != send.Session || fg != hwnd && fg != 0) return;
                await Task.Delay(25);
            }
            await Task.Delay(60);
            bool Current()
            {
                if (!ClipHost.Options.ClipboardEnabled || !ClipHost.Options.ClipboardAutoPaste) return false;
                var stamp = Native.ReadClipboardStamp();
                return send.CanSend(presentation, Native.ForegroundIdentity(), stamp) && Native.GetClipboardSequenceNumber() == stamp.Sequence;
            }
            if (!Native.SendCtrlV(Current)) Log.Write("Colagem automática cancelada ou incompleta.");
        }
        catch (FileNotFoundException)
        {
            if (Active()) await Info(Localization.T("Arquivos não encontrados"),
                Localization.T("Os arquivos deste item não existem mais e não há cópia salva."));
        }
        catch (Exception ex) { Log.Write(Localization.T("Colar: ") + ex); }
        finally { sending = false; }
    }

    public void TogglePin(ClipVM vm)
    {
        int index = vm.Focused ? ClipList.Items.IndexOf(vm) : -1;
        if (!store.TryTogglePin(vm.Item))
        {
            _ = Info(Localization.T("Área de transferência"), Localization.T("Não foi possível salvar a fixação. Tente novamente."));
            return;
        }
        store.Sort();
        vm.RaisePin();
        ClipHost.NotifyUsageChanged();
        RefreshClip(false);
        FocusAfterRemoval(index);
    }

    async void DeleteItem(ClipItem it)
    {
        int index = vms.TryGetValue(it.Id, out var vm) && vm.Focused ? ClipList.Items.IndexOf(vm) : -1;
        long session = presentation;
        var deletion = store.DeleteAsync(it);
        if (!store.Items.Contains(it))
        {
            vms.Remove(it.Id);
            RefreshClip(false);
            FocusAfterRemoval(index);
        }
        var result = await deletion;
        ClipHost.NotifyUsageChanged();
        if (panelVisible && presentation == session && !suppressHide && result is ClipDeletion.Failed or ClipDeletion.Pending)
            await ReportDeletion(result == ClipDeletion.Pending ? 1 : 0, result == ClipDeletion.Failed ? 1 : 0);
    }

    void FocusAfterRemoval(int index)
    {
        if (index < 0) return;
        if (ClipList.Items.Count == 0) { FocusFirstCard(true); return; }
        index = Math.Min(index, ClipList.Items.Count - 1);
        var session = presentation;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!panelVisible || session != presentation || index >= ClipList.Items.Count || editing != null) return;
            if (ClipList.ContainerFromIndex(index) is ListViewItem li) li.Focus(FocusState.Keyboard);
            else ClipList.Focus(FocusState.Keyboard);
        });
    }

    async void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        var pending = store.PlanClear();
        int n = pending.Length;
        if (n == 0) return;
        var dlg = new ContentDialog
        {
            Title = global::WinStatusBar.Services.Localization.T("Limpar tudo"),
            Content = global::WinStatusBar.Services.Localization.F("Excluir {0:N0} itens? Os itens fixados serão mantidos.", new object[] {n}),
            PrimaryButtonText = global::WinStatusBar.Services.Localization.T("Excluir"),
            CloseButtonText = global::WinStatusBar.Services.Localization.T("Cancelar"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };
        suppressHide = true;
        try
        {
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
            var result = await store.ClearUnpinnedAsync(pending);
            ClosePreview();
            vms.Clear();
            RefreshClip(true);
            if (panelVisible && (result.Pending > 0 || result.Failed > 0)) await ReportDeletion(result.Pending, result.Failed);
        }
        finally { suppressHide = false; }
    }

    Task ReportDeletion(int pending, int failed)
    {
        var lines = new List<string>();
        if (pending > 0) lines.Add(Localization.F("{0:N0} exclusões pendentes. O histórico tentará novamente ao reabrir.", pending));
        if (failed > 0) lines.Add(Localization.F("{0:N0} itens não puderam ser excluídos.", failed));
        return Info(Localization.T("Área de transferência"), string.Join("\n", lines));
    }

    async Task Info(string title, string text)
    {
        suppressHide = true;
        try { await new ContentDialog { Title = title, Content = text, CloseButtonText = "OK", XamlRoot = Content.XamlRoot }.ShowAsync(); }
        catch (Exception ex) { Log.Write("Aviso indisponível: " + ex.Message); }
        finally { suppressHide = false; }
    }

    static string RelTime(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalSeconds < 60) return global::WinStatusBar.Services.Localization.T("agora");
        if (d.TotalMinutes < 60) return global::WinStatusBar.Services.Localization.F("há {0} min", new object[] {(int)d.TotalMinutes});
        if (t.Date == DateTime.Today) return "hoje às " + t.ToString("HH:mm");
        if (t.Date == DateTime.Today.AddDays(-1)) return "ontem às " + t.ToString("HH:mm");
        return t.ToString("dd/MM/yyyy HH:mm");
    }

    static MenuFlyoutItem Item(string text, string glyph, Action a)
    {
        var mi = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        mi.Click += (_, _) => a();
        return mi;
    }

    public void ShowItemMenu(ClipVM vm, FrameworkElement anchor)
    {
        var it = vm.Item;
        var mf = new MenuFlyout();
        mf.Items.Add(new MenuFlyoutItem
        {
            Text = $"{vm.Cat.Name} · {(it.Source != null ? it.Source + " · " : "")}{RelTime(it.LastUsed)}",
            Icon = new FontIcon { Glyph = vm.Cat.Glyph, Foreground = vm.CategoryBrush, FontFamily = vm.CategoryFont },
            IsEnabled = false,
        });
        mf.Items.Add(new MenuFlyoutSeparator());
        mf.Items.Add(Item(Localization.T("Prévia"), "\uE8A7", () => ShowPreview(vm)));
        mf.Items.Add(Item(vm.NameTip, "\uE70F", () => EditName(vm)));
        mf.Items.Add(Item(global::WinStatusBar.Services.Localization.T("Colar"), "", () => _ = Choose(it, false, true)));
        if (it.Kind != "image") mf.Items.Add(Item(global::WinStatusBar.Services.Localization.T("Colar como texto sem formatação"), "", () => _ = Choose(it, true, true)));
        mf.Items.Add(Item(global::WinStatusBar.Services.Localization.T("Copiar"), "", () => _ = Choose(it, false, false)));
        mf.Items.Add(new MenuFlyoutSeparator());
        mf.Items.Add(Item(it.Pinned ? global::WinStatusBar.Services.Localization.T("Desafixar") : global::WinStatusBar.Services.Localization.T("Fixar"), it.Pinned ? "" : "", () => TogglePin(vm)));
        if (it.Kind == "link")
            mf.Items.Add(Item(global::WinStatusBar.Services.Localization.T("Abrir link"), "", () => OpenLink(it)));
        if (it.Kind == "image")
        {
            mf.Items.Add(Item(global::WinStatusBar.Services.Localization.T("Abrir imagem"), "", () => Open(store.ImagePath(it))));
            mf.Items.Add(Item(global::WinStatusBar.Services.Localization.T("Salvar imagem como..."), "", () => _ = SaveImageAs(it)));
        }
        if (it.Kind == "files" && Store.ResolveFile(it, 0) is string p0)
        {
            mf.Items.Add(Item(global::WinStatusBar.Services.Localization.T("Abrir"), "", () => Open(p0)));
            mf.Items.Add(Item(global::WinStatusBar.Services.Localization.T("Mostrar na pasta"), "", () => { Process.Start("explorer.exe", "/select,\"" + p0 + "\""); HidePanel(); }));
        }
        mf.Items.Add(new MenuFlyoutSeparator());
        mf.Items.Add(Item(global::WinStatusBar.Services.Localization.T("Excluir"), "", () => DeleteItem(it)));
        mf.ShowAt(anchor);
    }

    void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); HidePanel(); }
        catch (Exception ex) { Log.Write("Abrir: " + ex.Message); }
    }

    async Task SaveImageAs(ClipItem it)
    {
        var picker = new FileSavePicker { SuggestedFileName = "imagem_" + it.Created.ToString("yyyyMMdd_HHmmss") };
        picker.FileTypeChoices.Add(global::WinStatusBar.Services.Localization.T("Imagem PNG"), new List<string> { ".png" });
        InitializeWithWindow.Initialize(picker, hwnd);
        suppressHide = true;
        try
        {
            var f = await picker.PickSaveFileAsync();
            if (f != null) File.Copy(store.ImagePath(it), f.Path, true);
        }
        catch (Exception ex) { Log.Write(global::WinStatusBar.Services.Localization.T("Salvar imagem: ") + ex.Message); }
        finally { suppressHide = false; }
    }

    // ================================================================== emojis
    void BuildEmojiChrome()
    {
        // Seletor de tom de pele
        string[] hands = { "✋", "✋🏻", "✋🏼", "✋🏽", "✋🏾", "✋🏿" };
        string[] names = { global::WinStatusBar.Services.Localization.T("Padrão"), global::WinStatusBar.Services.Localization.T("Pele clara"), global::WinStatusBar.Services.Localization.T("Pele morena clara"), global::WinStatusBar.Services.Localization.T("Pele morena"), global::WinStatusBar.Services.Localization.T("Pele morena escura"), global::WinStatusBar.Services.Localization.T("Pele escura") };
        for (int i = 0; i < hands.Length; i++)
        {
            int tone = i;
            var b = new Button
            {
                Content = new TextBlock { Text = hands[i], FontFamily = new FontFamily("Segoe UI Emoji"), FontSize = 18 },
                Width = 40, Height = 40, Padding = new Thickness(0),
            };
            ToolTipService.SetToolTip(b, names[i]);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, names[i]);
            b.Click += (_, _) => { EmojiCatalog.SetTone(tone); ToneButtonText.Text = hands[tone]; ToneFlyout.Hide(); };
            TonePanel.Children.Add(b);
        }
        ToneButtonText.Text = hands[Math.Clamp(EmojiCatalog.Tone, 0, 5)];

        BuildEmojiCategoryBar("Smileys & Emotion");
    }

    string emojiCategory;
    void BuildEmojiCategoryBar(string selected)
    {
        emojiCategory = selected;
        BuildIconBar(EmojiCategoryBar, EmojiCatalog.GroupInfo.Select(g => (g.Id, g.Icon, (string)null, g.Title)), selected,
            id => { BuildEmojiCategoryBar(id); JumpToGroup(id); });
    }

    void EmojiSearch_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        emojiDebounce.Stop(); emojiDebounce.Start();
    }

    void RefreshEmoji()
    {
        emojiDirty = false;
        string q = EmojiSearch.Text.Trim();
        if (q.Length > 0) emojiDirty = true; // ao limpar a pesquisa, volta a lista completa
        emojiGroups = q.Length == 0 ? EmojiCatalog.BuildGroups() : EmojiCatalog.Search(q);
        EmojiGrid.ItemsSource = new CollectionViewSource { IsSourceGrouped = true, Source = emojiGroups }.View;
        EmojiCategoryBar.Visibility = tab == "emoji" && q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (q.Length == 0) BuildEmojiCategoryBar(emojiCategory ?? emojiGroups.FirstOrDefault()?.Id ?? "Smileys & Emotion");
    }

    void JumpToGroup(string id)
    {
        if (EmojiSearch.Text.Length > 0) { EmojiSearch.Text = ""; RefreshEmoji(); }
        var g = emojiGroups?.FirstOrDefault(x => x.Id == id);
        if (g != null && g.Count > 0) EmojiGrid.ScrollIntoView(g[0], ScrollIntoViewAlignment.Leading);
    }

    async void EmojiGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not EmojiVM vm || !panelVisible || sending || suppressHide) return;
        sending = true;
        suppressHide = true;
        var send = new ClipSend(presentation, previous);
        bool Current() => panelVisible && tab == "emoji" && ClipHost.Options.ClipboardEnabled &&
            send.CanSend(presentation, Native.ForegroundIdentity());
        try
        {
            string text = vm.Display;
            EmojiCatalog.AddRecent(vm.Base);
            emojiDirty = true;
            var target = send.Target;
            if (!target.Known || Native.IsShellWindow(target.Handle) || Native.IsElevatedAboveUs(target.Handle) ||
                target != Native.Identify(target.Handle) || !Native.SetForegroundWindow(target.Handle))
            {
                // Sem foco confirmado, conservar o comportamento de copiar para colagem manual.
                if (panelVisible && send.Session == presentation) await clip.PutTextAsync(text);
                return;
            }
            await Task.Delay(50);
            bool sent = Native.SendText(text, Current);
            await Task.Delay(60);
            if (Current()) Native.SetForegroundWindow(hwnd);
            if (!sent && send.Session == presentation && panelVisible && Native.GetForegroundWindow() == hwnd)
                await Info(Localization.T("Emoji"), Localization.T("O Windows não confirmou o envio completo do emoji."));
        }
        catch (Exception ex) { Log.Write("Envio do emoji: " + ex.Message); }
        finally { suppressHide = false; sending = false; }
    }
}

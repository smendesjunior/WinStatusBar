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
    bool panelVisible, suppressHide;
    IntPtr prevHwnd;
    string tab = "clip";
    List<EmojiGroup> emojiGroups;

    public ClipWindow(Store s, ClipboardService c)
    {
        InitializeComponent();
        Title = global::WinStatusBar.Services.Localization.T("Windows Clipmanager");
        store = s; clip = c;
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
        SystemBackdrop = new TintBackdrop();
        appWin.Closing += (_, e) => { e.Cancel = true; HidePanel(); };
        Activated += OnActivated;

        // Monitor da area de transferencia (WM_CLIPBOARDUPDATE)
        clipDebounce = DispatcherQueue.CreateTimer();
        clipDebounce.Interval = TimeSpan.FromMilliseconds(150); clipDebounce.IsRepeating = false;
        clipDebounce.Tick += (_, _) => clip.RequestCapture(); // lê numa thread própria: um app lento não trava o painel
        subclass = SubclassProc;
        Native.SetWindowSubclass(hwnd, subclass, (UIntPtr)1, UIntPtr.Zero);
        Interop.Win32.EnforceChromeless(hwnd);
        if (!Native.AddClipboardFormatListener(hwnd)) Log.Write("AddClipboardFormatListener falhou");
        clip.Changed += () => { if (panelVisible && tab == "clip") RefreshClip(false); else clipDirty = true; };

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
        ClipList.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(Bar_Wheel), true);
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
        EmojiAtlas.Ensure(EmojiCatalog.AllGlyphs(), scale, DispatcherQueue);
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
        if (msg == 0x031D) { clipDebounce.Stop(); clipDebounce.Start(); }
        if (msg == 0x0021 /* WM_MOUSEACTIVATE */ && panelVisible && tab == "clip" && keepOpen && !suppressHide)
            TrackTarget(Native.GetForegroundWindow());
        if (msg is 0x007E or 0x001A or 0x02E0 && panelVisible) // vídeo, área útil ou DPI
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
    string activeSource;
    DateTime lastTimeUpdate;
    bool trackingTarget;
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
        if (fg != hwnd) prevHwnd = fg;
        monitorPoint = anchor is { } a ? new Native.POINT { X = a.X, Y = a.Y } : Native.CaretOrCursor(prevHwnd);
        Place();
        bool opening = !panelVisible;
        long current = ++presentation;
        if (opening)
        {
            foreach (var id in vms.Where(kv => kv.Value.Item.Kind == "files").Select(kv => kv.Key).ToList()) vms.Remove(id);
            activeSource = null;
            clipDirty = true;
            clipFilter = "all";
            SetSearch(false);
            if (EmojiSearch.Text.Length > 0) { EmojiSearch.Text = ""; emojiDirty = true; }
        }
        SelectTab(which);
        panelVisible = true;
        Shelf.IsHitTestVisible = true;
        if (opening)
        {
            ClipMotion.Slide(Shelf, 0, (float)(lastHeight * 96d / monitorDpi), 280, resume: appWin.IsVisible);
            appWin.Show(true);
        }
        Activate();
        Native.ForceForeground(hwnd);
        EnsureShown(current);
        UpdateSource(prevHwnd);
        visibleTimer.Start();
        FocusFirst(anchor == null);
    }

    // O Windows pode recusar a primeira troca de foco. Nunca disputar o foco se o usuário já voltou ao destino.
    async void EnsureShown(long current)
    {
        if (Native.GetForegroundWindow() == hwnd) return;
        await Task.Delay(90);
        if (current != presentation || !panelVisible || Native.GetForegroundWindow() == hwnd) return;
        Native.keybd_event(0xE8, 0, 0, UIntPtr.Zero);
        Native.keybd_event(0xE8, 0, 2, UIntPtr.Zero);
        Native.ForceForeground(hwnd);
    }

    public void HidePanel()
    {
        if (!panelVisible) return;
        panelVisible = false;
        SetKeyboardCard(null);
        long current = ++presentation;
        visibleTimer.Stop();
        searchDebounce.Stop();
        emojiDebounce.Stop();
        Shelf.IsHitTestVisible = false;
        ClipMotion.Slide(Shelf, 0, (float)(lastHeight * 96d / monitorDpi), 165, onHidden: () =>
        {
            if (panelVisible || presentation != current) return;
            appWin.Hide();
            ClosePreview();
        });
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
        if (target == hwnd || target == IntPtr.Zero || target == prevHwnd || Native.GetAncestor(target, 3) == hwnd) return;
        prevHwnd = target;
        UpdateSource(target);
    }

    async void UpdateSource(IntPtr target)
    {
        if (trackingTarget || tab != "clip") return;
        trackingTarget = true;
        string source = await Task.Run(() => ClipSourceIcons.NameForWindow(target));
        trackingTarget = false;
        if (!panelVisible || tab != "clip") return;
        if (target != prevHwnd) { UpdateSource(prevHwnd); return; }
        if (source == activeSource) return;
        activeSource = source;
        if (clipFilter == "source") { clipFilter = "all"; RefreshClip(true); }
        else BuildClipCategoryBar();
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
        appWin.MoveAndResize(new RectInt32(rect.X, rect.Y, rect.Width, rect.Height));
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
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!panelVisible || previewItem != null || Native.GetForegroundWindow() != hwnd) return;
            if (tab == "emoji") { EmojiSearch.Focus(FocusState.Programmatic); return; }
            FocusFirstCard(keyboard);
        });
    }

    void SelectTab(string which)
    {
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
        else if (clipDirty) RefreshClip(true);
        if (switched) ClipMotion.Slide(emoji ? EmojiView : ClipView, emoji ? 28 : -28, 0, 185, true);
    }

    bool clipDirty = true, emojiDirty = true;

    public void Invalidate()
    {
        var ids = store.Items.Select(i => i.Id).ToHashSet();
        foreach (var id in vms.Keys.Where(k => !ids.Contains(k)).ToList()) vms.Remove(id);
        if (previewItem != null && !ids.Contains(previewItem.Item.Id)) ClosePreview();
        clipDirty = true;
        if (panelVisible && tab == "clip") RefreshClip(false);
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
        if (tab == "clip") UpdateSource(prevHwnd);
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
        if (suppressHide || !panelVisible) return;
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
        else if (ctrl && e.Key == VirtualKey.C) _ = Choose(vm.Item, false, false);
        else if (e.Key == VirtualKey.Delete) DeleteItem(vm.Item);
        else if (e.Key == VirtualKey.Space) ShowPreview(vm);
        else if (IsShift() && e.Key == VirtualKey.F10) ShowItemMenu(vm, li);
        else return;
        e.Handled = true;
    }

    void Root_CharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (suppressHide || !panelVisible || previewItem != null || char.IsControl(e.Character) || e.Character == ' ') return;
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

    void ClipSearch_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Down) { searchDebounce.Stop(); RefreshClip(true); FocusFirstCard(true); e.Handled = true; }
        else if (e.Key == VirtualKey.Enter)
        {
            searchDebounce.Stop(); RefreshClip(true);
            if (ClipList.Items.FirstOrDefault() is ClipVM first) _ = Choose(first.Item, IsShift(), true);
            e.Handled = true;
        }
    }

    void FocusFirstCard(bool keyboard)
    {
        if (ClipList.Items.Count == 0) { if (!searching) FindButton.Focus(FocusState.Programmatic); return; }
        ClipList.ScrollIntoView(ClipList.Items[0], ScrollIntoViewAlignment.Leading);
        ClipList.UpdateLayout();
        if (ClipList.ContainerFromIndex(0) is ListViewItem li) li.Focus(keyboard ? FocusState.Keyboard : FocusState.Programmatic);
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
    string lastSource;
    void BuildClipCategoryBar()
    {
        var counts = new Dictionary<string, int>();
        foreach (var it in store.Items)
        {
            string k = Category.Of(it).Key;
            counts[k] = counts.GetValueOrDefault(k) + 1;
            if (it.Pinned) counts["pinned"] = counts.GetValueOrDefault("pinned") + 1;
            if (activeSource != null && activeSource == it.Source) counts["source"] = counts.GetValueOrDefault("source") + 1;
        }
        counts["all"] = store.Items.Count;
        string[] primary = ["all", "link", "text", "file", "image", "pinned"];
        if (!primary.Contains(clipFilter) && counts.GetValueOrDefault(clipFilter) == 0) clipFilter = "all";
        // Os mesmos filtros continuam montados ao digitar e em cópias do mesmo tipo.
        if (activeFilter != null && (string)activeFilter.Tag == clipFilter && activeSource == lastSource &&
            lastCounts.Count == counts.Count && lastCounts.Keys.All(counts.ContainsKey))
        {
            foreach (var button in ClipCategoryBar.Children.OfType<Button>())
            {
                string key = (string)button.Tag;
                if (lastCounts.GetValueOrDefault(key) == counts.GetValueOrDefault(key)) continue;
                var label = (TextBlock)((StackPanel)button.Content).Children[1];
                Label(button, $"{label.Text} ({counts.GetValueOrDefault(key):N0})");
            }
            lastCounts = counts;
            return;
        }
        lastCounts = counts;
        lastSource = activeSource;
        activeFilter = null;
        ClipCategoryBar.Children.Clear();
        if (counts.GetValueOrDefault("source") > 0)
            AddFilter("source", activeSource, "\uECAA", 0, counts["source"]);
        foreach (var key in primary)
        {
            var item = Category.Filters.First(f => f.Key == key);
            uint color = key switch { "link" => 0xFA3951, "text" => 0xFFB700, "file" => 0x00C784, "image" => 0x7889EE, _ => 0u };
            AddFilter(key, key == "all" ? Localization.T("Área de transferência") : item.Name,
                key == "all" ? "\uE77F" : item.Glyph, color, counts.GetValueOrDefault(key));
        }
        foreach (var f in Category.Filters)
            if (!primary.Contains(f.Key) && counts.ContainsKey(f.Key))
                AddFilter(f.Key, f.Name, f.Glyph, f.Rgb, counts[f.Key]);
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
            if (key == "source") LoadFilterIcon(name, row, icon);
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
            b.Loaded += (_, _) => AlignFilterPill();
            b.SizeChanged += (_, _) => AlignFilterPill();
        }
        Label(b, $"{name} ({count:N0})");
        b.Click += (_, _) => SelectFilter(key);
        ClipCategoryBar.Children.Add(b);
    }

    static async void LoadFilterIcon(string name, StackPanel row, FontIcon icon)
    {
        var source = await ClipSourceIcons.GetAsync(name);
        if (source != null && row.Children.Contains(icon))
            row.Children[0] = new Image { Source = source, Width = 14, Height = 14 };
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

    void RefreshClip(bool resetScroll)
    {
        clipDirty = false;
        BuildClipCategoryBar();
        string q = ClipSearch.Text.Trim();
        var list = new List<ClipVM>();
        foreach (var it in store.Items)
        {
            if (!(clipFilter == "source" ? it.Source == activeSource : Category.InFilter(it, clipFilter)) || !Match(it, q)) continue;
            if (!vms.TryGetValue(it.Id, out var vm)) vms[it.Id] = vm = new ClipVM(it);
            list.Add(vm);
        }

        // Só medir os contêineres realizados. O restante do histórico continua virtualizado.
        var old = new Dictionary<ClipVM, double>();
        if (!resetScroll && panelVisible && ClipList.IsLoaded && Views.AnimationGate.Allowed)
            foreach (var card in RealizedCards())
                old[(ClipVM)card.Content] = card.ActualOffset.X;
        var focused = Root.XamlRoot != null && Native.GetForegroundWindow() == hwnd
            ? FocusManager.GetFocusedElement(Root.XamlRoot) as ListViewItem : null;
        var previous = focused?.Content as ClipVM;
        bool keyboard = focused?.FocusState == FocusState.Keyboard;
        var scroll = FindChild<ScrollViewer>(ClipList);
        double offset = resetScroll ? 0 : scroll?.HorizontalOffset ?? 0;
        if (resetScroll || (keyboardCard != null && !list.Contains(keyboardCard))) SetKeyboardCard(null);
        if (resetScroll || ClipList.ItemsSource is not ObservableCollection<ClipVM> current
            || !ClipBarChanges.Apply(current, list))
            ClipList.ItemsSource = new ObservableCollection<ClipVM>(list);
        if (list.Count > 0)
        {
            if (resetScroll) ClipList.ScrollIntoView(list[0], ScrollIntoViewAlignment.Leading);
            if (panelVisible && ClipList.IsLoaded)
            {
                ClipList.UpdateLayout();
                if (scroll != null && Math.Abs(scroll.HorizontalOffset - offset) > .5)
                    scroll.ChangeView(offset, null, null, true);
                foreach (var card in RealizedCards())
                {
                    var vm = (ClipVM)card.Content;
                    vm.RefreshMetadata();
                    if (vm == previous) card.Focus(keyboard ? FocusState.Keyboard : FocusState.Programmatic);
                    if (old.Count == 0) continue;
                    if (old.TryGetValue(vm, out double from))
                    {
                        float dx = (float)(from - card.ActualOffset.X);
                        if (Math.Abs(dx) > .5) ClipMotion.Slide(card, dx, 0, 220);
                    }
                    else ClipMotion.Appear(card);
                }
            }
        }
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

    static bool Match(ClipItem it, string q)
    {
        if (q.Length == 0) return true;
        foreach (var term in q.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string tl = EmojiCatalog.Normalize(term);
            bool kind = (tl == "imagem" && it.Kind == "image") || (tl == "link" && it.Kind == "link") ||
                        (tl == "arquivo" && it.Kind == "files") || (tl.StartsWith("fixad") && it.Pinned);
            bool cat = tl.Length >= 3 && EmojiCatalog.Normalize(Category.Of(it).Name).StartsWith(tl);
            bool hit = kind || cat
                || (it.Text?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                || (it.Source?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false);
            if (!hit) return false;
        }
        return true;
    }

    void Bar_Wheel(object sender, PointerRoutedEventArgs e)
    {
        var pointer = e.GetCurrentPoint(Root).Properties;
        if (pointer.IsHorizontalMouseWheel || pointer.MouseWheelDelta == 0) return;
        var scroll = FindChild<ScrollViewer>(ClipList);
        if (scroll == null || scroll.ScrollableWidth <= 0) return;
        double step = Math.Max(60, ClipList.ActualHeight - 10);
        double x = ClipBarLayout.Scroll(scroll.HorizontalOffset, scroll.ScrollableWidth, step, pointer.MouseWheelDelta);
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
        PreviewPicture.Source = null;
        PreviewOpen.Visibility = vm.Item.Kind == "link" ? Visibility.Visible : Visibility.Collapsed;
        var text = vm.Item.Text ?? "";
        PreviewContent.Text = vm.Item.Kind == "link" ? $"{vm.LinkTitle}\n{vm.LinkAddress}" :
            SecretMask.Mask(text.Length > 100_000 ? text[..100_000] + "…" : text);
        PreviewContent.Visibility = vm.ImageVisibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        ClipView.Visibility = Visibility.Collapsed;
        Preview.Visibility = Visibility.Visible;
        BackButton.Focus(FocusState.Programmatic);
        ClipMotion.Slide(Preview, 0, 16, 180, true);
        if (vm.ImageVisibility != Visibility.Visible) return;
        try
        {
            var path = vm.Item.Kind == "image" ? store.ImagePath(vm.Item) : Store.ResolveFile(vm.Item, 0);
            using var stream = File.OpenRead(path);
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

    void OpenLink(ClipItem item)
    {
        var link = item.Text.Trim();
        if (link.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) link = "https://" + link;
        if (Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "ftp" or "mailto")
            Open(uri.AbsoluteUri);
    }

    void ClipList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ClipVM vm) _ = Choose(vm.Item, IsShift(), true);
    }

    async Task Choose(ClipItem it, bool plain, bool paste)
    {
        var target = prevHwnd;
        long session = presentation;
        try
        {
            if (!await clip.PutAsync(it, plain))
            {
                await Info(global::WinStatusBar.Services.Localization.T("Arquivos não encontrados"), global::WinStatusBar.Services.Localization.T("Os arquivos deste item não existem mais e não há cópia salva."));
                return;
            }
        }
        catch (Exception ex) { Log.Write(global::WinStatusBar.Services.Localization.T("Colar: ") + ex); return; }
        if (!panelVisible || session != presentation || target != prevHwnd) return;
        if (store.Items.Contains(it))
        {
            // A lista será refeita na próxima abertura. Não reordenar os cartões durante a saída.
            clip.Bump(it, notify: false);
            clipDirty = true;
        }
        if (!paste || !ClipHost.Options.ClipboardAutoPaste || target == IntPtr.Zero || !Native.IsWindow(target) || Native.IsShellWindow(target))
        {
            HidePanel();
            return;
        }
        // Devolve o foco ANTES de esconder o painel: enquanto o painel está em primeiro plano o Windows deixa a barra
        // escolher a próxima janela. Escondendo antes, o Windows ativava outra janela (às vezes a errada), recusava a
        // troca e o Ctrl+V caía no lugar errado ou em lugar nenhum.
        Native.ForceForeground(target);
        HidePanel();
        long closing = presentation;
        for (int i = 0; i < 20 && !Native.IsForeground(target); i++)
        {
            await Task.Delay(25);
            if (closing != presentation) return;
            if (i == 4) Native.ForceForeground(target);
        }
        if (!Native.IsForeground(target))
        {
            Log.Write($"Colar: o app de destino não voltou ao primeiro plano ({Native.Describe(target)}; em primeiro plano: {Native.Describe(Native.GetForegroundWindow())}). O item ficou na área de transferência.");
            return;
        }
        if (Native.IsElevatedAboveUs(target))
        {
            Log.Write($"Colar: {Native.Describe(target)} roda como administrador; o Windows bloqueia o Ctrl+V automático. O item ficou na área de transferência.");
            return;
        }
        await Task.Delay(60); // o app de destino termina de receber o foco antes das teclas
        if (closing != presentation || !Native.IsForeground(target)) return;
        if (Native.SendCtrlV() == 0)
        {
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            Log.Write($"Colar: o Windows recusou o Ctrl+V para {Native.Describe(target)} (erro {error}).");
        }
    }

    public void TogglePin(ClipVM vm)
    {
        vm.Item.Pinned = !vm.Item.Pinned;
        store.Save(vm.Item);
        store.Sort();
        vm.RaisePin();
        RefreshClip(false);
    }

    void DeleteItem(ClipItem it)
    {
        int index = vms.TryGetValue(it.Id, out var vm) ? ClipList.Items.IndexOf(vm) : -1;
        bool keyboard = vm?.Focused == true;
        store.Delete(it);
        vms.Remove(it.Id);
        RefreshClip(false);
        if (!keyboard || index < 0) return;
        if (ClipList.Items.Count == 0) { FocusFirstCard(true); return; }
        index = Math.Min(index, ClipList.Items.Count - 1);
        ClipList.ScrollIntoView(ClipList.Items[index]);
        ClipList.UpdateLayout();
        if (ClipList.ContainerFromIndex(index) is ListViewItem li) li.Focus(FocusState.Keyboard);
    }

    async void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        var pending = store.Items.Where(i => !i.Pinned).Select(i => (Item: i, i.LastUsed)).ToArray();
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
            foreach (var (item, lastUsed) in pending)
                if (!item.Pinned && item.LastUsed == lastUsed) store.Delete(item);
            ClosePreview();
            vms.Clear();
            RefreshClip(true);
        }
        finally { suppressHide = false; }
    }

    async Task Info(string title, string text)
    {
        suppressHide = true;
        try { await new ContentDialog { Title = title, Content = text, CloseButtonText = "OK", XamlRoot = Content.XamlRoot }.ShowAsync(); }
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
        if (e.ClickedItem is not EmojiVM vm) return;
        string text = vm.Display;
        EmojiCatalog.AddRecent(vm.Base);
        emojiDirty = true; // "Usados recentemente" e atualizado na proxima abertura (como no nativo)
        if (prevHwnd == IntPtr.Zero || Native.IsShellWindow(prevHwnd))
        {
            // Sem um app de destino: copia o emoji
            await clip.PutTextAsync(text);
            return;
        }
        // Digita o emoji no app de origem e mantem o painel aberto (como o nativo)
        suppressHide = true;
        try
        {
            Native.SetForegroundWindow(prevHwnd);
            await Task.Delay(50);
            Native.SendText(text);
            await Task.Delay(60);
            Native.ForceForeground(hwnd);
        }
        finally { suppressHide = false; }
    }
}

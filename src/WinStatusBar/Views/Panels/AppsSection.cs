using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WinStatusBar.Services;

namespace WinStatusBar.Views.Panels;

/// <summary>
/// Aplicativos abertos no formato do Gerenciador de Tarefas (agrupados, com memória, uso da CPU e "Finalizar
/// tarefa"), com a pesquisa de processos. Fica no painel da memória; a lista se atualiza a cada 5 s com o painel
/// aberto. O uso da CPU de cada aplicativo é a soma dos processos dele, medida entre duas atualizações (como no
/// Gerenciador de Tarefas: 100% = todos os núcleos ocupados).
/// </summary>
internal sealed class AppsSection
{
    private readonly TextBlock _appsTitle = Title(global::WinStatusBar.Services.Localization.T("Aplicativos"));
    private readonly StackPanel _apps = new() { Spacing = 0 };
    private readonly HashSet<string> _expanded = new();
    private bool _open, _loadingApps, _disposed;
    private readonly WinStatusBar.Core.Settings.SettingsService _settings;
    private readonly FrameworkElement _appsSection;
    private readonly TextBox _search = new()
    {
        PlaceholderText = global::WinStatusBar.Services.Localization.T("Pesquisar processos, inclusive em segundo plano"),
        FontSize = 12, Margin = new Thickness(0, 6, 0, 2), MinHeight = 0,
    };
    private int _searchVersion;
    private bool _debouncing;
    private readonly PanelRefresh _timer;
    private string Query => _search.Text.Trim();
    private readonly CpuTracker _cpu = new();
    private readonly AppListState _state = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private bool _refreshRequested;
    private Action? _removeConfirmation;
    private int _permissionVersion;

    /// <summary>Título, pesquisa e lista, para pôr no corpo do painel.</summary>
    public StackPanel Root { get; } = new();
    public bool Enabled => _settings.Current.CpuPanelApps;

    public AppsSection(WinStatusBar.Core.Settings.SettingsService settings)
    {
        _settings = settings;
        _timer = new(5, () =>
        {
            if (_open && Enabled && !_loadingApps && !_debouncing) _ = RefreshAppsAsync();
        });
        _settings.Changed += SettingsChanged;
        _appsSection = Section(_appsTitle);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, _search.PlaceholderText);
        ((StackPanel)_appsSection).Children.Add(_search);
        _search.TextChanged += (_, _) =>
        {
            InvalidateList();
            _debouncing = true;
            _refreshRequested = false;
            ShowStatus(Localization.T("Pesquisando…"));
            _ = SearchSoonAsync(++_searchVersion);
        };
        _search.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape && _search.Text.Length > 0) { _search.Text = ""; e.Handled = true; } };
        Root.Children.Add(_appsSection);
        Root.Children.Add(_apps);
    }

    public void Start()
    {
        _open = true;
        Root.Visibility = Enabled ? Visibility.Visible : Visibility.Collapsed;
        _timer.Start();
        if (Enabled)
        {
            ShowStatus(Localization.T("Lendo…"));
            _ = RefreshAppsAsync();
            _ = SecondReadAsync(_searchVersion);
        }
    }

    private void ShowStatus(string text)
    {
        _appsTitle.Text = Localization.T("Aplicativos");
        ToolTipService.SetToolTip(_appsTitle, null);
        _apps.Children.Clear();
        _apps.Children.Add(Caption(text, 12));
    }

    /// <summary>O uso da CPU precisa de duas leituras: a segunda vem logo, sem esperar os 5 s.</summary>
    private async Task SecondReadAsync(int version)
    {
        await Task.Delay(1500);
        if (_open && !_disposed && Enabled && version == _searchVersion && !Core.Presence.Away) await RefreshAppsAsync();
    }

    private void InvalidateList()
    {
        _state.Invalidate();
        _removeConfirmation?.Invoke();
        _removeConfirmation = null;
    }

    private void SettingsChanged(object? sender, EventArgs args)
    {
        if (_settings.Current.AllowEndTask && Enabled) return;
        // Revogue antes de despachar para a UI, inclusive se a preferência for religada em seguida.
        Interlocked.Increment(ref _permissionVersion);
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed) return;
            InvalidateList();
            if (_open) _ = RefreshAppsAsync();
        });
    }

    public void Stop()
    {
        _open = false;
        _timer.Stop();
        _debouncing = _refreshRequested = false;
        _searchVersion++;
        InvalidateList();
    }

    /// <summary>Painel fechado: uma leitura dos processos guarda a base da CPU, então a 1ª lista ao abrir já traz o uso.</summary>
    public void Prewarm() { if (Enabled && !_open) _ = RefreshAppsAsync(); }

    public void Dispose()
    {
        _disposed = true;
        _settings.Changed -= SettingsChanged;
        Stop();
    }

    private async Task SearchSoonAsync(int version)
    {
        await Task.Delay(250);
        if (version != _searchVersion || _disposed) return;
        _debouncing = false;
        if (!_open) return;
        await RefreshAppsAsync();
    }

    private async Task RefreshAppsAsync()
    {
        int generation = _state.Generation;
        if (_disposed || !Enabled || _debouncing || !_state.CanRender(generation)) return;
        if (_loadingApps) { _refreshRequested = true; return; }
        _loadingApps = true;
        string query = Query;
        bool Current() => !_disposed && _open && Enabled && _state.CanRender(generation) && query == Query;
        try
        {
            // A pesquisa e a captura compartilham uma única fila. Cada lista carrega sua própria medição.
            if (query.Length > 0)
            {
                var (found, usage) = await Task.Run(() =>
                {
                    var result = RunningApps.Search(query);
                    return (result, _cpu.Sample(result.SelectMany(g => g.Processes)));
                });
                if (!Current()) return;
                _appsTitle.Text = Localization.T("Aplicativos");
                ToolTipService.SetToolTip(_appsTitle, null);
                _apps.Children.Clear();
                if (found.Count == 0) _apps.Children.Add(Caption(Localization.F("Nenhum processo com \"{0}\".", query), 12));
                foreach (var group in found) _apps.Children.Add(ProcessRow(group, usage));
                return;
            }

            var (apps, cpu) = await Task.Run(() =>
            {
                var result = RunningApps.Capture();
                return (result, _cpu.Sample(result.SelectMany(g => g.Processes)));
            });
            if (!Current()) return;
            long totalMemory = apps.SelectMany(app => app.Processes).DistinctBy(process => process.Pid)
                .Sum(process => Math.Max(0, process.WorkingSet));
            double? totalCpu = cpu.For(apps.SelectMany(app => app.Processes));
            _appsTitle.Text = global::WinStatusBar.Services.Localization.F("Aplicativos ({0}) · {1} de RAM", new object?[] { apps.Count, FormatAppMemory(totalMemory) })
                + (totalCpu is null ? "" : " · CPU " + CpuTracker.Text(totalCpu));
            ToolTipService.SetToolTip(_appsTitle, global::WinStatusBar.Services.Localization.T(
                "Soma da memória residente dos processos dos aplicativos listados. Memória compartilhada pode ser contada em mais de um processo; não representa toda a RAM usada pelo Windows."));
            var focused = Root.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is ToggleButton
                { Tag: ProcessIdentity identity, FocusState: FocusState.Keyboard } ? identity : null;
            _apps.Children.Clear();
            if (apps.Count == 0) { _apps.Children.Add(Caption(global::WinStatusBar.Services.Localization.T("Nenhum aplicativo com janela aberta."), 12)); return; }
            foreach (var app in apps)
            {
                _apps.Children.Add(AppRow(app, cpu, out var toggle));
                if (focused is not null && focused == app.Root.Identity) toggle.Focus(FocusState.Keyboard);
            }
        }
        catch (Exception ex)
        {
            if (Current()) ShowStatus(Localization.T("Não foi possível consultar os aplicativos. Tentando novamente…"));
            App.Log(global::WinStatusBar.Services.Localization.T("Painel CPU (aplicativos): ") + ex.Message);
        }
        finally
        {
            _loadingApps = false;
            if (_refreshRequested)
            {
                _refreshRequested = false;
                if (_open && !_disposed) _ = RefreshAppsAsync();
            }
        }
    }

    private FrameworkElement ProcessRow(ProcessGroup group, AppCpuSample usage)
    {
        var container = new StackPanel();
        var header = new Grid { Height = 36, Padding = new Thickness(2, 0, 6, 0), CornerRadius = new CornerRadius(4), ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var glyph = IconService.ShellGlyph(group.IconSource, "");
        header.Children.Add(glyph);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = group.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        string kind = group.HasWindow ? global::WinStatusBar.Services.Localization.T("com janela") : global::WinStatusBar.Services.Localization.T("segundo plano");
        string count = group.Processes.Count > 1 ? " · " + global::WinStatusBar.Services.Localization.F("{0} processos", group.Processes.Count) : "";
        string pid = group.Processes.Count == 1 ? $" · PID {group.Processes[0].Pid}" : "";
        var subtitle = Caption(group.Image + count + pid + " · " + kind, 10);
        subtitle.MaxLines = 1; subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        names.Children.Add(subtitle);
        ToolTipService.SetToolTip(names, string.Join("\n", group.Processes.Take(15).Select(p => $"{p.Label} · PID {p.Pid}")) + "\n" + group.IconSource);
        Grid.SetColumn(names, 1); header.Children.Add(names);
        var memory = new TextBlock { Text = FormatAppMemory(group.Processes.Sum(p => Math.Max(0, p.WorkingSet))), FontSize = 12, MinWidth = 72, TextAlignment = TextAlignment.Right };
        Grid.SetColumn(memory, 3); header.Children.Add(memory);
        var cpu = CpuCell(usage.For(group.Processes));
        Grid.SetColumn(cpu, 2); header.Children.Add(cpu);
        var endButton = new Button { Content = global::WinStatusBar.Services.Localization.T("Finalizar tarefa"), FontSize = 11, Padding = new Thickness(9, 2, 9, 3), MinHeight = 0, Height = 24 };
        endButton.Visibility = _settings.Current.AllowEndTask && !group.Critical ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(endButton, Localization.F("Finalizar {0}", group.Name));
        endButton.Click += (_, _) => ShowConfirm(container, group.Name, group.Processes);
        Grid.SetColumn(endButton, 4); header.Children.Add(endButton);
        if (group.Critical) ToolTipService.SetToolTip(header, Localization.T("Processo protegido ou sem identidade verificável."));
        foreach (var child in header.Children.OfType<FrameworkElement>()) child.VerticalAlignment = VerticalAlignment.Center;
        container.Children.Add(header);
        return container;
    }

    /// <summary>Coluna do uso da CPU (soma dos processos; "—" na primeira leitura).</summary>
    private static TextBlock CpuCell(double? percent)
    {
        var cell = new TextBlock { Text = CpuTracker.Text(percent), FontSize = 12, MinWidth = 46, TextAlignment = TextAlignment.Right };
        if (percent >= 25) cell.Foreground = PanelKit.Res("AccentTextFillColorPrimaryBrush");
        ToolTipService.SetToolTip(cell, global::WinStatusBar.Services.Localization.T("Uso da CPU somado dos processos (100% = todos os núcleos)."));
        return cell;
    }

    private static string FormatAppMemory(long bytes) => bytes <= 0 ? "—"
        : bytes >= 1073741824 ? $"{bytes / 1073741824.0:N2} GB" : $"{bytes / 1048576.0:N1} MB";

    private FrameworkElement AppRow(AppGroup app, AppCpuSample usage, out ToggleButton expand)
    {
        var container = new StackPanel();
        bool expanded = _expanded.Contains(app.Key);
        var chevron = new FontIcon { Glyph = expanded ? "" : "", FontSize = 10, Foreground = WinStatusBar.Services.ThemeBrushes.Get("TextFillColorSecondaryBrush") };
        var header = new Grid { Height = 30, Padding = new Thickness(2, 0, 6, 0), CornerRadius = new CornerRadius(4), Background = Transparent, ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.Children.Add(chevron);
        var glyph = IconService.ShellGlyph(app.IconSource, "");
        Grid.SetColumn(glyph, 1); header.Children.Add(glyph);
        var name = new TextBlock
        {
            Text = app.Processes.Count > 1 ? $"{app.Name} ({app.Processes.Count})" : app.Name,
            FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1,
        };
        ToolTipService.SetToolTip(name, app.Name);
        Grid.SetColumn(name, 2); header.Children.Add(name);
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var appCpu = CpuCell(usage.For(app.Processes));
        Grid.SetColumn(appCpu, 3); header.Children.Add(appCpu);
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var memory = new TextBlock
        {
            Text = FormatAppMemory(app.Processes.DistinctBy(process => process.Pid).Sum(process => Math.Max(0, process.WorkingSet))),
            FontSize = 12, MinWidth = 72, TextAlignment = TextAlignment.Right,
        };
        ToolTipService.SetToolTip(memory, global::WinStatusBar.Services.Localization.T("Memória RAM residente somada de todos os processos deste aplicativo."));
        Grid.SetColumn(memory, 4); header.Children.Add(memory);
        var endButton = new Button
        {
            Content = global::WinStatusBar.Services.Localization.T("Finalizar tarefa"), FontSize = 11, Padding = new Thickness(9, 2, 9, 3), MinHeight = 0, Height = 24,
        };
        ToolTipService.SetToolTip(endButton, $"Finalizar {app.Name}");
        endButton.Click += (_, _) => ShowConfirm(container, app.Name, app.Processes, app, force: false);
        AutomationProperties.SetName(endButton, Localization.F("Finalizar {0}", app.Name));
        endButton.Visibility = _settings.Current.AllowEndTask && app.CanClose ? Visibility.Visible : Visibility.Collapsed;
        foreach (var child in header.Children.OfType<FrameworkElement>()) child.VerticalAlignment = VerticalAlignment.Center;

        var details = new StackPanel { Visibility = expanded ? Visibility.Visible : Visibility.Collapsed, Margin = new Thickness(44, 0, 6, 4) };
        foreach (var p in app.Processes.Take(40))
        {
            var row = new Grid { Height = 22, ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock { Text = $"{p.Label} · PID {p.Pid}", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
            var mem = Caption(p.WorkingSet > 0 ? $"{p.WorkingSet / 1048576.0:N1} MB" : "—", 11);
            mem.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(mem, 1); row.Children.Add(label); row.Children.Add(mem);
            details.Children.Add(row);
        }
        if (app.Processes.Count > 40) details.Children.Add(Caption($"+ {app.Processes.Count - 40} processos", 11));

        var toggle = new ToggleButton
        {
            Content = header, IsChecked = expanded, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new Thickness(0), Background = Transparent, Tag = app.Root.Identity,
        };
        expand = toggle;
        AutomationProperties.SetName(toggle, $"{name.Text} · CPU {appCpu.Text} · RAM {memory.Text}");
        void SetExpanded(bool open)
        {
            details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            chevron.Glyph = open ? "" : "";
            AutomationProperties.SetItemStatus(toggle, Localization.T(open ? "Expandido" : "Recolhido"));
            if (open) _expanded.Add(app.Key); else _expanded.Remove(app.Key);
        }
        SetExpanded(expanded);
        toggle.Checked += (_, _) => SetExpanded(true);
        toggle.Unchecked += (_, _) => SetExpanded(false);
        // O botão de finalizar é irmão do ToggleButton para que não acione a expansão.
        var actions = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 0, 6, 0) };
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.Children.Add(toggle);
        Grid.SetColumn(endButton, 1); actions.Children.Add(endButton);

        var menu = new MenuFlyout();
        PopupMaterial.Apply(menu);
        var switchTo = new MenuFlyoutItem { Text = global::WinStatusBar.Services.Localization.T("Alternar para"), Icon = new FontIcon { Glyph = "" } };
        switchTo.Click += (_, _) => RunningApps.SwitchTo(app);
        var end = new MenuFlyoutItem { Text = global::WinStatusBar.Services.Localization.T("Finalizar tarefa"), Icon = new FontIcon { Glyph = "" } };
        end.Click += (_, _) => ShowConfirm(container, app.Name, app.Processes, app, force: false);
        menu.Items.Add(switchTo);
        if (_settings.Current.AllowEndTask && app.CanClose) menu.Items.Add(end);
        toggle.ContextFlyout = menu;

        container.Children.Add(actions);
        container.Children.Add(details);
        return container;
    }

    /// <summary>O alvo e a permissão são revistos no clique e imediatamente antes de cada efeito.</summary>
    private void ShowConfirm(StackPanel container, string name, IReadOnlyList<AppProcess> members, AppGroup? app = null, bool force = true)
    {
        if (_disposed || !_open || !Enabled || !_settings.Current.AllowEndTask || !_apps.Children.Contains(container)) return;
        var targets = force ? members.Where(RunningApps.CanForce).ToArray()
            : members.Where(m => app!.Windows.Any(w => w.Target == m.Identity && RunningApps.CanClose(w))).ToArray();
        if (targets.Length == 0) return;
        object token = new();
        int version = Volatile.Read(ref _permissionVersion);
        if (!_state.Begin(token)) return;
        bool Allowed() => _state.IsCurrent(token) && Volatile.Read(ref _permissionVersion) == version
                          && _settings.Current.AllowEndTask && Enabled;
        void Dismiss()
        {
            if (!_state.IsCurrent(token)) return;
            InvalidateList();
            _ = RefreshAppsAsync();
        }

        var box = new Grid
        {
            Padding = new Thickness(12, 8, 8, 8), Margin = new Thickness(26, 2, 0, 6), RowSpacing = 6,
            CornerRadius = new CornerRadius(6), Background = ThemeBrushes.Get("CardBackgroundFillColorSecondaryBrush"),
        };
        box.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        box.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var text = new TextBlock
        {
            Text = force && app is not null ? Localization.F("{0} não respondeu. Forçar o encerramento?", name)
                : Localization.F("Finalizar {0}?", name),
            FontSize = 12, TextWrapping = TextWrapping.Wrap,
        };
        var hint = Caption(force ? Localization.T("Encerramento forçado: alterações não salvas serão perdidas.")
            : Localization.T("O app recebe o pedido de fechar, como no botão X."), 11);
        var info = new StackPanel { Spacing = 3 };
        info.Children.Add(text);
        info.Children.Add(Caption(targets[0].Identity!.ImagePath + " · " + Localization.F("Sessão {0}", targets[0].Identity!.Session)));
        var ok = PanelKit.Small(new Button { Content = Localization.T(force && app is not null ? "Forçar" : "Finalizar") });
        var cancel = PanelKit.Small(new Button { Content = Localization.T("Cancelar") });
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle)) ok.Style = (Style)accentStyle;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 1);
        box.Children.Add(info); box.Children.Add(buttons);

        var choices = new List<(CheckBox Check, AppProcess Process)>();
        CheckBox? selectAll = null;
        if (force && targets.Length > 1)
        {
            // Só a raiz do app é pré-selecionada. Homônimos e processos auxiliares exigem seleção explícita.
            var all = new CheckBox { Content = Localization.T("Selecionar todos"), MinHeight = 26 };
            selectAll = all;
            info.Children.Add(all);
            var list = new StackPanel();
            foreach (var target in targets)
            {
                string label = $"PID {target.Pid} · {target.Label}";
                var check = new CheckBox { Content = label, IsChecked = target == app?.Root, MinHeight = 26 };
                ToolTipService.SetToolTip(check, label);
                choices.Add((check, target));
                list.Children.Add(check);
            }
            void UpdateSelection()
            {
                int count = choices.Count(c => c.Check.IsChecked == true);
                all.IsChecked = count == choices.Count;
                ok.IsEnabled = count > 0;
            }
            foreach (var choice in choices) choice.Check.Click += (_, _) => UpdateSelection();
            all.Click += (_, _) =>
            {
                foreach (var choice in choices) choice.Check.IsChecked = all.IsChecked == true;
                UpdateSelection();
            };
            UpdateSelection();
            info.Children.Add(new ScrollViewer { Content = list, MaxHeight = 145, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        }
        else info.Children.Add(Caption(string.Join(" · ", targets.Select(p => $"PID {p.Pid} · {p.Label}"))));
        info.Children.Add(hint);
        container.Children.Insert(1, box);
        _removeConfirmation = () => container.Children.Remove(box);
        cancel.Click += (_, _) => Dismiss();
        ok.Click += async (_, _) =>
        {
            if (!Allowed()) { Dismiss(); return; }
            ok.IsEnabled = cancel.IsEnabled = false;
            try
            {
                if (force)
                {
                    var selected = choices.Count == 0 ? targets : choices.Where(c => c.Check.IsChecked == true).Select(c => c.Process).ToArray();
                    if (selectAll is not null) selectAll.IsEnabled = false;
                    foreach (var choice in choices) choice.Check.IsEnabled = false;
                    int failed = await Task.Run(() => RunningApps.ForceEnd(selected, Allowed));
                    if (!Allowed() || failed == 0) { Dismiss(); return; }
                    text.Text = Localization.F("{0} processo(s) não puderam ser finalizados.", failed);
                    hint.Text = Localization.T("A identidade do processo mudou ou o Windows recusou o encerramento.");
                    ok.Visibility = Visibility.Collapsed;
                    cancel.Content = Localization.T("Fechar"); cancel.IsEnabled = true;
                    return;
                }
                if (app is null) { Dismiss(); return; }
                var windows = app.Windows.Where(w => targets.Any(t => t.Identity == w.Target));
                if (RunningApps.RequestClose(windows, Allowed) == 0) { Dismiss(); return; }
                hint.Text = Localization.T("Aguardando o aplicativo fechar…");
                for (int i = 0; i < 10; i++)
                {
                    await Task.Delay(500);
                    if (!Allowed() || !RunningApps.IsRunning(app)) { Dismiss(); return; }
                }
                if (!app.CanForce || !Allowed()) { Dismiss(); return; }
                InvalidateList();
                ShowConfirm(container, app.Name, app.Processes, app, force: true);
            }
            catch (Exception ex)
            {
                App.Log("Finalizar tarefa: " + ex.Message);
                Dismiss();
            }
        };
    }

    private static readonly Brush Transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    private static TextBlock Title(string text) => PanelKit.Title(text);
    private static TextBlock Caption(string text, double size = 11) => PanelKit.Caption(text, size);

    private static FrameworkElement Section(TextBlock title)
    {
        var section = new StackPanel { Spacing = 1, Margin = new Thickness(0, 12, 0, 4) };
        section.Children.Add(title);
        return section;
    }
}

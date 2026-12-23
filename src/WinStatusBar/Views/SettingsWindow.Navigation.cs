using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WinStatusBar.Core.Settings;
using WinStatusBar.Services;
using Windows.System;

namespace WinStatusBar.Views;

public sealed partial class SettingsWindow
{
    private readonly Dictionary<Border, string> _accountTitles = new();
    private readonly Dictionary<Border, Image> _accountImages = new();
    private readonly Dictionary<Grid, string> _accountRows = new();
    private readonly List<SettingLink> _links = [];

    private readonly Border _locationMarker = new()
    {
        IsHitTestVisible = false, Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(2)
    };
    private int _navigationRevision;

    public sealed record SettingLink(string Label, string Location, NavigationViewItem? Page,
        FrameworkElement? Target, Expander[] Parents, string Keywords = "")
    {
        internal SettingsSearchTerm Search { get; } = new(Label, Location, Keywords);
        public override string ToString() => Label;
    }

    private StackPanel SettingsPage(string tag) => tag switch
    {
        "system" => SystemPage, "appearance" => AppearancePage, "ai" => AiPage, "command" => CommandPage,
        "gpu" => GpuPage, "clip" => ClipPage, _ => _organizedPages[tag]
    };

    private void BuildSettingsIndex()
    {
        var overlay = new Canvas { IsHitTestVisible = false };
        overlay.Children.Add(_locationMarker);
        SettingsPages.Children.Add(overlay);
        AutomationProperties.SetName(SettingsSearch, Localization.T("Pesquisar configurações"));
        var find = new KeyboardAccelerator { Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control };
        find.Invoked += (_, args) => { SettingsSearch.Focus(FocusState.Keyboard); args.Handled = true; };
        Root.KeyboardAccelerators.Add(find);
        string category = Localization.T("Aplicativo");
        foreach (var page in NavItems().ToArray())
        {
            string tag = (string)page.Tag;
            if (tag is "system" or "accounts" or "gpu")
            {
                category = tag switch
                {
                    "accounts" => Localization.T("Inteligência artificial"),
                    "gpu" => Localization.T("Computador"),
                    _ => Localization.T("Aplicativo")
                };
                Nav.MenuItems.Insert(Nav.MenuItems.IndexOf(page), new NavigationViewItemHeader { Content = category });
            }
            if (tag == SettingsNavigation.Footer) category = Localization.T("Aplicativo");
            IndexPage(page, category);
        }
    }

    private void IndexPage(NavigationViewItem page, string category)
    {
        string tag = (string)page.Tag;
        string title = (string)page.Content;
        var content = SettingsPage(tag);
        _links.Add(new(title, category, page, content, [], tag switch
        {
            "command" => Localization.T("Chat da barra"),
            "accounts" => "login contas chaves api",
            "models" => "reparos corrigir problemas",
            "gpu" => "sensores cpu gpu ram",
            _ => ""
        }));
        string section = "";
        string topic = "";
        Action? open = null;
        string sectionKeywords = "";
        void Section(string label, FrameworkElement target, Expander[] parents)
        {
            section = label;
            sectionKeywords = label switch
            {
                "IA local" => "ollama qwen",
                "Claude Code" => "anthropic",
                "Codex" => "openai",
                "Grok" => "xai",
                _ when label == Localization.T("Voz nos aplicativos oficiais") => "microfone microphone audio",
                _ when label == Localization.T("Permissões") => "acoes editar terminal windows",
                _ => ""
            };
            var link = new SettingLink(label, title, page, target, parents, topic + " " + sectionKeywords);
            _links.Add(link);
        }
        void Entry(string label, FrameworkElement target, Expander[] parents, string keywords = "")
        {
            if (string.IsNullOrWhiteSpace(label)) return;
            string path = section.Length == 0 ? title : title + "  ›  " + section;
            _links.Add(new(label, path, page, target, parents, topic + " " + sectionKeywords + " " + keywords));
        }

        // Percorra os elementos declarados, mesmo nas páginas ainda não exibidas. Não
        // percorra modelos visuais, campos de senha, textos de diagnóstico ou dados de conta.
        void Visit(FrameworkElement element, Expander[] parents, Grid? row)
        {
            if (_panelTitles.TryGetValue(element, out var name))
            {
                topic = name;
                open = _openTopic[element];
                section = "";
                sectionKeywords = "";
                if (element is Panel group && (group.Children.FirstOrDefault() as TextBlock)?.Text != name &&
                    group.Children.FirstOrDefault() is not Border)
                    _links.Add(new(name, title, page, element, []));
            }
            if (open != null) _openTopic[element] = open;
            if (element == ModulesList)
                foreach (var module in _modules) Entry(module.Title, element, parents);
            switch (element)
            {
                case TextBlock text when ReferenceEquals(text.Style, Root.Resources["GroupTitle"]):
                    Section(text.Text, text, parents);
                    break;
                case TextBlock text when text == TintValueText || text == ScaleValueText ||
                    text == TemperatureStatusText || text == _hwStatus:
                    break;
                case TextBlock text when ReferenceEquals(text.Style, Root.Resources["SettingTitle"]):
                    Entry(text.Text, row ?? element, parents, Keywords(row));
                    break;
                case Expander expander:
                    if (expander.Header is string heading) Section(heading, expander, [.. parents, expander]);
                    else Entry(AutomationProperties.GetName(expander), expander, [.. parents, expander]);
                    if (expander.Content is FrameworkElement inner) Visit(inner, [.. parents, expander], row);
                    break;
                case Border { Child: FrameworkElement child } border:
                    if (_accountTitles.TryGetValue(border, out var service)) Section(service, border, parents);
                    Visit(child, parents, row);
                    break;
                case Panel panel:
                    if (panel is Grid grid)
                    {
                        row = grid;
                        if (_accountRows.TryGetValue(grid, out var label)) Entry(label, grid, parents);
                    }
                    foreach (var part in panel.Children.OfType<FrameworkElement>()) Visit(part, parents, row);
                    break;
            }
        }
        Visit(content, [], null);
    }

    private string Keywords(Grid? row)
    {
        if (row is null) return "";
        // Parent visual pode ser nulo enquanto a página ainda está recolhida.
        static bool Contains(Panel panel, FrameworkElement control) =>
            panel.Children.Any(child => child == control || child is Panel nested && Contains(nested, control));
        bool Has(FrameworkElement control) => Contains(row, control);
        if (Has(ThemeBox)) return "escuro claro dark light cores";
        if (Has(MonitorBox)) return "tela display monitor";
        if (Has(StartupSwitch)) return "iniciar inicializacao startup windows";
        if (Has(NetworkBox)) return "wifi ethernet internet";
        if (Has(LocalSwitch) || Has(LocalProcessesBox)) return "ollama qwen";
        if (Has(ScaleSlider)) return "tamanho zoom fonte";
        if (Has(PrivacySwitch)) return "ocultar privacidade";
        return "";
    }

    private SettingLink[] FindSettings(string text)
    {
        string query = SettingsSearchTerm.Normalize(text);
        if (query.Length == 0) return [];
        return _links.Select(link => (Link: link, Score: link.Search.Score(query)))
            .Where(hit => hit.Score > 0).OrderByDescending(hit => hit.Score)
            .ThenBy(hit => hit.Link.Location.Contains('›'))
            .Select(hit => hit.Link).Take(30).ToArray();
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        var matches = FindSettings(sender.Text);
        if (matches.Length == 0 && !string.IsNullOrWhiteSpace(sender.Text))
            matches = [new(Localization.T("Nenhuma configuração encontrada"), Localization.T("Tente outro termo"), null, null, [])];
        sender.ItemsSource = matches;
    }

    private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var link = args.ChosenSuggestion as SettingLink ?? FindSettings(args.QueryText).FirstOrDefault();
        if (link?.Page is null || link.Target is null) return;
        sender.Text = "";
        sender.ItemsSource = null;
        Nav.SelectedItem = link.Page;
        if (link.Target == SettingsPage(_visiblePage) && _topics.TryGetValue(_visiblePage, out var tabs))
            tabs(0);
        else SelectTopic(link.Target);
        if (Nav.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftCompact) Nav.IsPaneOpen = false;
        RevealSetting(link);
    }

    private async void RevealSetting(SettingLink link)
    {
        int revision = ++_navigationRevision;
        _locationMarker.Visibility = Visibility.Collapsed;
        if (link.Target is not { } target) return;
        bool opening = link.Parents.Any(parent => !parent.IsExpanded);
        foreach (var parent in link.Parents) parent.IsExpanded = true;
        if (opening) await Task.Delay(330);
        else await Task.Yield();
        if (revision != _navigationRevision || _closingForExit) return;
        PageScroll.UpdateLayout();
        if (target == ModulesList && _modules.FirstOrDefault(m => m.Title == link.Label) is { } module &&
            ModulesList.ContainerFromItem(module) is FrameworkElement container) target = container;
        if (!target.IsLoaded || target.ActualHeight == 0) return;
        var point = target.TransformToVisual(SettingsPages).TransformPoint(default);
        // Preserve o título e as abas quando o resultado já cabe na primeira tela.
        bool pageOrTab = target == SettingsPage(_visiblePage) || _panelTitles.ContainsKey(target);
        double offset = pageOrTab || point.Y + target.ActualHeight + 24 <= PageScroll.ViewportHeight
            ? 0 : Math.Max(0, point.Y - 18);
        PageScroll.ChangeView(null, offset, null, true);
        if (pageOrTab) return;
        Canvas.SetLeft(_locationMarker, point.X);
        Canvas.SetTop(_locationMarker, point.Y);
        _locationMarker.Width = target.ActualWidth;
        _locationMarker.Height = target.ActualHeight;
        _locationMarker.BorderBrush = ThemeBrushes.Get("AccentTextFillColorPrimaryBrush");
        _locationMarker.Visibility = Visibility.Visible;
        await Task.Delay(1800);
        if (revision == _navigationRevision) _locationMarker.Visibility = Visibility.Collapsed;
    }
}

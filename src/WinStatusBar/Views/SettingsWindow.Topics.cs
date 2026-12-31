using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using WinStatusBar.Services;

namespace WinStatusBar.Views;

public sealed partial class SettingsWindow
{
    // Cada marcador inicia uma aba. Os controles são os mesmos, com seus vínculos,
    // validações e eventos. A navegação só troca a visibilidade dos painéis.
    private readonly StackPanel _memorySettings = new() { Spacing = 12 };
    private readonly Dictionary<FrameworkElement, string> _starts = [];
    private readonly Dictionary<FrameworkElement, string> _panelTitles = [];
    private readonly Dictionary<string, Action<int>> _topics = [];
    private readonly Dictionary<FrameworkElement, Action> _openTopic = [];

    private FrameworkElement TopicStart(FrameworkElement start, string label)
    {
        _starts.Add(start, label);
        return start;
    }

    private FrameworkElement TopicTitle(string label, string? tab = null) => TopicStart(GroupTitle(label), tab ?? label);

    private void SelectTopic(FrameworkElement target)
    {
        if (_openTopic.TryGetValue(target, out var show)) show();
    }

    private void BuildTopics()
    {
        TopicStart(BarItemsStart, Localization.T("Itens da barra"));
        TopicStart(ShortcutsHost, Localization.T("Atalhos"));
        TopicStart(BarColorsStart, Localization.T("Aparência"));
        TopicStart(TrackStart, Localization.T("Monitoramento"));
        TopicStart(QuotaStart, Localization.T("Cotas"));
        TopicStart(TasksStart, Localization.T("Tarefas"));
        TopicStart(DetailPanelsHost, Localization.T("Painéis"));
        TopicStart(TempsStart, Localization.T("Temperaturas"));
        TopicStart(GpuStart, "GPU");
        TopicStart(SensorOptionsStart, Localization.T("Avançado"));
        TopicStart(NetworkGroup, Localization.T("Rede"));
        TopicStart(_batterySection!, Localization.T("Bateria"));
        TopicStart(DiagnosticsPage, Localization.T("Diagnóstico"));
        _organizedPages["models"].Children.Add(TopicStart(_memorySettings, Localization.T("Memória")));
        foreach (var (card, service) in _accountTitles)
        {
            // Os dois cartões do Google e os dois do DeepSeek ficam juntos.
            string name = service switch
            {
                "Gemini" or "Google Antigravity" => "Google · Gemini",
                "DeepSeek Chat" or "DeepSeek · API" => "DeepSeek",
                "Microsoft Copilot" => "Copilot",
                "Claude Code" => "Claude",
                "IA local" => Localization.T("IA local"),
                _ => service
            };
            TopicStart(card, name);
        }
        TopicStart(_customApiSection!, Localization.T("API própria"));
        foreach (var page in NavItems()) SplitPage((string)page.Tag);
    }

    private void SplitPage(string tag)
    {
        var page = SettingsPage(tag);
        var blocks = page.Children.OfType<FrameworkElement>().SkipWhile(e => !_starts.ContainsKey(e)).ToArray();
        if (blocks.Length == 0) return;
        var groups = new Dictionary<string, StackPanel>();
        StackPanel? panel = null;
        foreach (var block in blocks)
        {
            if (_starts.TryGetValue(block, out var name) && !groups.TryGetValue(name, out panel))
            {
                panel = new StackPanel { Spacing = page.Spacing, Visibility = Visibility.Collapsed };
                groups.Add(name, panel);
                _panelTitles.Add(panel, name);
            }
            page.Children.Remove(block);
            panel!.Children.Add(block);
        }

        var panels = groups.Values.ToArray();
        var names = groups.Keys.ToArray();
        var buttons = new List<ToggleButton>();
        var bar = new SelectorBar();
        int current = -1;
        void Select(int index)
        {
            if (index < 0 || index >= panels.Length) return;
            if (buttons.Count != 0)
                for (int i = 0; i < buttons.Count; i++) buttons[i].IsChecked = i == index;
            if (current == index) return;
            if (current >= 0)
            {
                if (tag == "command") CancelHotkeyRecording();
                if (tag == "about") ResetDiagnostics();
                panels[current].Visibility = Visibility.Collapsed;
            }
            current = index;
            panels[index].Visibility = Visibility.Visible;
            if (bar.Items.Count != 0) bar.SelectedItem = bar.Items[index];
            if (panels[index].Children.FirstOrDefault() == SensorOptionsStart) SensorOptionsStart.IsExpanded = true;
            if (!_loading && _visiblePage == tag)
            {
                _navigationRevision++;
                _locationMarker.Visibility = Visibility.Collapsed;
                PageScroll.ChangeView(null, 0, null, true);
            }
        }
        if (tag == "accounts")
        {
            var services = new Grid { RowSpacing = 6, ColumnSpacing = 6, Margin = new Thickness(0, 8, 0, 4) };
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                var first = panels[i].Children.FirstOrDefault();
                if (first is Border card && _accountImages.TryGetValue(card, out var source))
                {
                    var logo = new Image { Width = 18, Height = 18, Source = source.Source };
                    source.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) => logo.Source = source.Source);
                    line.Children.Add(logo);
                }
                else line.Children.Add(new FontIcon { Glyph = "\uE192", FontSize = 16 });
                line.Children.Add(new TextBlock { Text = names[i], VerticalAlignment = VerticalAlignment.Center });
                var button = new ToggleButton { Content = line, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(14, 9, 10, 9) };
                AutomationProperties.SetName(button, names[i]);
                button.Click += (_, _) => Select(index);
                buttons.Add(button);
                services.Children.Add(button);
            }
            void Arrange(double width)
            {
                int columns = Math.Clamp((int)(width / 174), 1, 3);
                if (services.ColumnDefinitions.Count == columns) return;
                services.ColumnDefinitions.Clear();
                services.RowDefinitions.Clear();
                for (int i = 0; i < columns; i++) services.ColumnDefinitions.Add(new ColumnDefinition());
                for (int i = 0; i < buttons.Count; i++)
                {
                    if (i % columns == 0) services.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    Grid.SetRow(buttons[i], i / columns);
                    Grid.SetColumn(buttons[i], i % columns);
                }
            }
            Arrange(650);
            services.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
            page.Children.Add(services);
        }
        else
        {
            foreach (var text in names)
            {
                var item = new SelectorBarItem { Text = text };
                AutomationProperties.SetName(item, text);
                bar.Items.Add(item);
            }
            bar.SelectionChanged += (_, _) => { if (bar.SelectedItem != null) Select(bar.Items.IndexOf(bar.SelectedItem)); };
            page.Children.Add(bar);
        }
        foreach (var group in panels) page.Children.Add(group);
        _topics[tag] = Select;
        for (int i = 0; i < panels.Length; i++)
        {
            int index = i;
            _openTopic[panels[i]] = () => Select(index);
        }
        Select(0);
    }
}

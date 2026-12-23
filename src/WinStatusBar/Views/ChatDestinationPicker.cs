using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WinStatusBar.Services;
using WinStatusBar.Views.Panels;
using L = WinStatusBar.Services.Localization;

namespace WinStatusBar.Views;

/// <summary>Mostra os modos de uma empresa sem trocar a IA até a escolha do destino.</summary>
internal sealed class ChatDestinationPicker
{
    internal sealed record Choice(string Name, ImageSource? Logo, string Glyph, bool Active, Action Choose, bool Enabled = true)
    {
        public string Company { get; init; } = "";
    }
    public Choice? Automatic { get; set; }
    public List<Choice> Chat { get; } = [];
    public List<Choice> Apis { get; } = [];
    public List<Choice> Apps { get; } = [];
    public List<Choice> Sites { get; } = [];

    public static Flyout Create(Func<ChatDestinationPicker> choices)
    {
        var host = new Border();
        var flyout = new Flyout { Content = host, Placement = FlyoutPlacementMode.Bottom };
        PopupMaterial.Apply(flyout);
        var style = new Style(typeof(FlyoutPresenter)) { BasedOn = flyout.FlyoutPresenterStyle };
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(7)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(ChatFluentSkin.CardRadius)));
        flyout.FlyoutPresenterStyle = style;
        // A lista muda ao entrar, sair de uma conta ou cadastrar uma API.
        flyout.Opening += (_, _) => host.Child = choices().Build(flyout);
        flyout.Closed += (_, _) => host.Child = null;
        return flyout;
    }

    private Grid Build(Flyout flyout)
    {
        var choices = Chat.Concat(Apis).Concat(Apps).Concat(Sites).ToArray();
        var companies = choices.GroupBy(c => c.Company).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var active = choices.FirstOrDefault(c => c.Active)?.Company;
        var selected = active ?? companies.FirstOrDefault()?.Key;
        var root = new Grid { Width = 434, MaxHeight = 430, RowSpacing = 5, ColumnSpacing = 7,
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(156) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        if (Automatic is not null)
        {
            var auto = Row(Automatic, flyout);
            auto.Margin = new Thickness(0, 0, 42, 0);
            Grid.SetColumnSpan(auto, 3);
            root.Children.Add(auto);
            var settings = new Button { Content = new FontIcon { Glyph = "\uE713", FontSize = 15 }, HorizontalAlignment = HorizontalAlignment.Right };
            ChatFluentSkin.StyleQuietButton(settings);
            settings.Padding = new Thickness(0);
            ChatFluentSkin.AttachHoverMotion(settings);
            AutomationProperties.SetName(settings, L.T("IAs e contas"));
            ToolTipService.SetToolTip(settings, L.T("IAs e contas"));
            settings.Click += (_, _) => { flyout.Hide(); App.Current.ShowSettings(page: "accounts"); };
            Grid.SetColumn(settings, 2);
            root.Children.Add(settings);
        }
        var rule = new Border { Height = 1, Background = ChatFluentSkin.Hairline };
        Grid.SetRow(rule, 1); Grid.SetColumnSpan(rule, 3);
        root.Children.Add(rule);
        var divider = new Border { Width = 1, Background = ChatFluentSkin.Hairline };
        Grid.SetRow(divider, 2); Grid.SetColumn(divider, 1);
        root.Children.Add(divider);
        var vendors = new StackPanel { Spacing = 2 };
        var modes = new StackPanel { Spacing = 2 };
        ScrollViewer Column(StackPanel content, int column)
        {
            var scroll = new ScrollViewer
            {
                Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            Grid.SetRow(scroll, 2); Grid.SetColumn(scroll, column);
            root.Children.Add(scroll);
            return scroll;
        }
        var left = Column(vendors, 0);
        var right = Column(modes, 2);
        var buttons = new Dictionary<string, Button>();
        void ShowCompany(string company)
        {
            foreach (var (name, button) in buttons)
            {
                if (name == company) button.Background = PanelKit.Res("SubtleFillColorSecondaryBrush");
                else button.ClearValue(Control.BackgroundProperty);
            }
            modes.Children.Clear();
            void Group(string heading, IEnumerable<Choice> items, bool link = false)
            {
                var rows = items.Where(c => c.Company == company).ToList();
                if (rows.Count == 0) return;
                var caption = PanelKit.Caption(heading, 12);
                caption.Margin = new Thickness(11, modes.Children.Count == 0 ? 7 : 13, 0, 4);
                AutomationProperties.SetHeadingLevel(caption, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
                modes.Children.Add(caption);
                foreach (var item in rows) modes.Children.Add(Row(item, flyout, link));
            }
            Group(L.T("Chat"), Chat.Concat(Apis));
            Group(L.T("Aplicativos"), Apps);
            Group(L.T("Sites oficiais"), Sites, true);
            right.ChangeView(null, 0, null, true);
            ChatFluentSkin.Enter(modes);
        }
        foreach (var group in companies)
        {
            string name = group.Key;
            var icon = group.FirstOrDefault(c => c.Logo != null)?.Logo;
            var vendor = new Choice(name, icon, "\uE774", name == active, () => ShowCompany(name));
            var button = Row(vendor, flyout, vendor: true);
            buttons[name] = button;
            vendors.Children.Add(button);
        }
        if (selected is not null)
        {
            ShowCompany(selected);
            left.Loaded += (_, _) => buttons[selected].StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        }
        ChatFluentSkin.Enter(vendors);
        return root;
    }

    private static Button Row(Choice item, Flyout flyout, bool link = false, bool vendor = false)
    {
        var line = new Grid { ColumnSpacing = 11 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (item.Logo is not null)
        {
            var logo = new Image { Width = 17, Height = 17 };
            ThemeIcon.SetSource(logo, item.Logo);
            line.Children.Add(logo);
        }
        else line.Children.Add(new FontIcon { Glyph = item.Glyph, FontSize = 16 });
        var label = new TextBlock
        {
            Text = item.Name, FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(label, 1);
        line.Children.Add(label);
        if (item.Active && !vendor || link)
        {
            var mark = new FontIcon
            {
                Glyph = link ? "\uE8A7" : "\uE73E", FontSize = link ? 12 : 14,
                Foreground = link ? PanelKit.Res("TextFillColorSecondaryBrush") : ChatFluentSkin.AccentText
            };
            Grid.SetColumn(mark, 2);
            line.Children.Add(mark);
        }
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = line, MinHeight = 36, CornerRadius = new CornerRadius(ChatFluentSkin.CardRadius - 8),
            Padding = new Thickness(10, 5, 13, 5), IsEnabled = item.Enabled
        };
        AutomationProperties.SetName(button, item.Name);
        if (item.Active)
        {
            AutomationProperties.SetItemStatus(button, L.T("Em uso"));
            label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            button.Background = PanelKit.Res("SubtleFillColorSecondaryBrush");
        }
        label.IsTextTrimmedChanged += (_, _) => ToolTipService.SetToolTip(button, label.IsTextTrimmed ? item.Name : null);
        ChatFluentSkin.AttachHoverMotion(button);
        button.Click += (_, _) => { if (!vendor) flyout.Hide(); item.Choose(); };
        return button;
    }
}

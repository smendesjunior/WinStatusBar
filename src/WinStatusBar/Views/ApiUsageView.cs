using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinStatusBar.Core.Ai;
using WinStatusBar.Services;
using WinStatusBar.Views.Panels;
namespace WinStatusBar.Views;

internal static class ApiUsageView
{
    private const string Vault = "WinStatusBar.OpenAiBilling";
    private static readonly UsageReportCache Cache = new();

    static ApiUsageView()
    {
        ApiKeyStore.Changed += resource => { if (resource == Vault) Cache.Select(null); };
    }

    public static FrameworkElement Build(double width = QuotaDetailsView.ContentWidth)
    {
        var settings = ((App)Application.Current).Settings.Current;
        Cache.Select(ApiKeyStore.Get(Vault));
        var root = new StackPanel { Width = width, Spacing = 6 };
        root.Children.Add(new TextBlock { Text = "OpenAI API", FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var balance = new TextBlock { FontSize = 20, TextWrapping = TextWrapping.Wrap };
        var validity = PanelKit.Caption("", 11);
        root.Children.Add(balance); root.Children.Add(validity);
        var charts = new Grid { RowSpacing = 6, ColumnSpacing = 6 };
        bool narrow = width < QuotaDetailsView.ContentWidth;
        charts.ColumnDefinitions.Add(new ColumnDefinition());
        if (narrow) charts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        else charts.ColumnDefinitions.Add(new ColumnDefinition());
        charts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); charts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var tokenChart = new ApiTokenChart(); var costChart = new ApiTokenChart("Costs"); var requestsChart = new ApiTokenChart("Requests");
        TextBlock Card(string name, ApiTokenChart chart)
        {
            var title = new TextBlock { Text = Localization.T(name), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            var content = new StackPanel { Spacing = 4 }; content.Children.Add(title); content.Children.Add(chart);
            var card = new Border { Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8), Background = PanelKit.Res("CardBackgroundFillColorDefaultBrush"), Child = content };
            if (narrow) Grid.SetRow(card, name == "Tokens" ? 0 : name == "Gastos" ? 1 : 2);
            else if (name == "Tokens") { Grid.SetRow(card, 0); Grid.SetColumnSpan(card, 2); }
            else { Grid.SetRow(card, 1); Grid.SetColumn(card, name == "Gastos" ? 0 : 1); }
            card.Visibility = (name == "Tokens" ? settings.ApiShowTokens : name == "Gastos" ? settings.ApiShowCosts : settings.ApiShowRequests) ? Visibility.Visible : Visibility.Collapsed;
            charts.Children.Add(card);
            return title;
        }
        var costsTitle = Card("Gastos", costChart);
        var tokensTitle = Card("Tokens", tokenChart);
        var requestsTitle = Card("Requisições", requestsChart);
        root.Children.Add(charts);
        var status = PanelKit.Caption("", 11); status.TextWrapping = TextWrapping.Wrap; root.Children.Add(status);
        var actions = (StackPanel)OpenAiDashboardView.Section();
        root.Children.Add(actions);
        var key = new PasswordBox { PlaceholderText = Localization.T("Chave administrativa"), PasswordRevealMode = PasswordRevealMode.Hidden };
        var save = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = Localization.T("Salvar e consultar"), IsEnabled = false, FontSize = 12 });
        key.PasswordChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(key.Password);
        var config = new StackPanel { Spacing = 6 };
        config.Children.Add(PanelKit.Caption(Localization.T("A chave administrativa é opcional e serve para os gráficos de uso e custos. O saldo vem do login na OpenAI."), 12));
        config.Children.Add(key); config.Children.Add(save);
        var configure = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = Localization.T("Gráficos…"), FontSize = 12 });
        // Configuração no próprio menu, abaixo dos botões (uma janela de diálogo do menu ficaria invisível e travaria os cliques).
        var configCard = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        configCard.Children.Add(new TextBlock { Text = Localization.T("Gráficos por chave administrativa"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        configCard.Children.Add(config);
        var hide = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = Localization.T("Fechar"), FontSize = 12 });
        hide.Click += (_, _) => configCard.Visibility = Visibility.Collapsed;
        configCard.Children.Add(hide);
        configure.Click += (_, _) =>
        {
            configCard.Visibility = configCard.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (configCard.Visibility == Visibility.Visible) key.Focus(FocusState.Programmatic);
        };
        ToolTipService.SetToolTip(configure, Localization.T("Configurar consulta direta por chave administrativa"));
        var row = actions.Children.OfType<StackPanel>().First(p => Equals(p.Tag, "actions"));
        if (narrow) row.Orientation = Orientation.Vertical;
        row.Children.Insert(row.Children.Count - 1, configure); // antes de "Sair…"
        root.Children.Add(configCard);
        bool directCharts = false;
        void Render()
        {
            var session = OpenAiDashboardSession.Display;
            var reports = directCharts ? null : session;
            var cached = Cache.Current;
            var days = reports?.Days ?? cached.Days;
            balance.Text = session?.Balance is { } available ? Localization.T("Saldo disponível") + $" · US$ {available:N2}" : Localization.T("Saldo disponível") + " · —";
            validity.Text = session?.Expiration is { } expires ? Localization.F("Próxima expiração: {0:d}", expires.ToLocalTime()) : "";
            validity.Visibility = validity.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            charts.Visibility = days is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
            status.Visibility = days is { Count: > 0 } || cached.Error is not null ? Visibility.Visible : Visibility.Collapsed;
            if (days is not { Count: > 0 })
            {
                tokenChart.Update([]); costChart.Update([]); requestsChart.Update([]);
                status.Text = cached.Error ?? ""; return;
            }
            costsTitle.Text = Localization.T("Gastos") + $" · US$ {days.Sum(d => d.Cost):N2}";
            tokensTitle.Text = Localization.T("Tokens") + $" · {days.Sum(d => d.Input + d.Output):N0}";
            requestsTitle.Text = days.Any(d => d.HasRequests) ? Localization.T("Requisições") + $" · {days.Sum(d => d.Requests):N0}" : Localization.T("Requisições") + " · —";
            tokenChart.Update(days); costChart.Update(days); requestsChart.Update(days);
            var updated = reports?.Updated ?? cached.Updated;
            status.Text = Localization.F("{0:d} a {1:d} · atualizado em {2:g}", days[0].Date, days[^1].Date, updated.ToLocalTime()) + (reports is null ? Localization.T(" · chave administrativa") : " · " + (reports.Account ?? Localization.T("conta conectada")) + Localization.T(" · filtros do painel OpenAI"));
            if (days.Any(d => !d.HasUsage || !d.HasCosts || !d.HasRequests)) status.Text += Localization.T(" · período parcial, apenas dias informados");
            if (reports is null && cached.Error is { } error) status.Text += " · " + error;
        }
        async Task Load(bool direct = false)
        {
            if (!direct && OpenAiDashboardView.Enabled)
            {
                Cache.Select(ApiKeyStore.Get(Vault));
                directCharts = false;
                Render();
                OpenAiDashboardView.Refresh();
                return;
            }
            var credential = ApiKeyStore.Get(Vault);
            Cache.Select(credential);
            directCharts = true;
            Render();
            if (string.IsNullOrEmpty(credential)) return;
            save.IsEnabled = false; status.Visibility = Visibility.Visible; status.Text = Localization.T("Consultando a API…");
            try { await Cache.RefreshAsync(credential, (k, ct) => ApiUsageClient.ReadAsync(k, ct)); }
            finally { save.IsEnabled = !string.IsNullOrWhiteSpace(key.Password); Render(); }
        }
        save.Click += async (_, _) =>
        {
            try
            {
                ApiKeyStore.Set(key.Password, Vault);
                key.Password = "";
                configCard.Visibility = Visibility.Collapsed;
                await Load(true);
            }
            catch (Exception ex) { status.Visibility = Visibility.Visible; status.Text = ex.Message; }
        };
        void KeyChanged(string resource)
        {
            if (resource == Vault) root.DispatcherQueue.TryEnqueue(() => { if (Cache.Current.Days is null) Render(); });
        }
        void SessionChanged() => root.DispatcherQueue.TryEnqueue(() => { directCharts = false; Render(); });
        var timer = root.DispatcherQueue.CreateTimer(); timer.Interval = TimeSpan.FromMinutes(settings.ApiUsageRefreshMinutes);
        timer.Tick += async (_, _) => await Load();
        root.Loaded += async (_, _) => { OpenAiDashboardSession.Changed += SessionChanged; ApiKeyStore.Changed += KeyChanged; timer.Start(); Cache.Select(ApiKeyStore.Get(Vault)); Render(); if (DateTimeOffset.Now - (OpenAiDashboardSession.Display?.Updated ?? Cache.Current.Attempted) > TimeSpan.FromMinutes(settings.ApiUsageRefreshMinutes)) await Load(); };
        root.Unloaded += (_, _) => { timer.Stop(); OpenAiDashboardSession.Changed -= SessionChanged; ApiKeyStore.Changed -= KeyChanged; };
        Render(); return root;
    }
}

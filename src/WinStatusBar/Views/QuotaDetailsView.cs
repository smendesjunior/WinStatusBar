using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Metrics;
using WinStatusBar.Core.Settings;
using WinStatusBar.Services;

namespace WinStatusBar.Views;

/// <summary>
/// Conteúdo do menu de detalhes de uma cota (Codex ou Claude): cada período com uso, disponível e renovação,
/// janelas adicionais informadas pela conta, créditos e resets avulsos disponíveis. Nada é estimado:
/// o que o provedor não informa aparece como "não informado".
/// </summary>
public static class QuotaDetailsView
{
    public const double ContentWidth = 380;
    private static Brush? _accent;
    private static bool _resetPending;
    private static int _resetRevision;
    internal static bool ResetPending => _resetPending || ApiResumeInline.Busy;
    private static string? _resetMessage;
    private static readonly Dictionary<string, string> ResetAttempts = new();

    /// <summary>Cor de destaque do Windows (UISettings), na variante legível para o tema do menu.</summary>
    private static Brush AccentBrush(bool dark)
    {
        try
        {
            var c = new Windows.UI.ViewManagement.UISettings().GetColorValue(
                dark ? Windows.UI.ViewManagement.UIColorType.AccentLight2 : Windows.UI.ViewManagement.UIColorType.AccentDark1);
            return new SolidColorBrush(c);
        }
        catch { return WinStatusBar.Services.ThemeBrushes.Get("AccentFillColorDefaultBrush"); }
    }

    /// <summary>Uma instância por abertura. Alterar leituras não recria os botões nem o contêiner rolável.</summary>
    internal sealed class Live
    {
        internal readonly Core.RenderState Layout = new();
        internal readonly List<Action<QuotaWindow, DateTimeOffset, bool>> Rows = [];
        internal TextBlock? Footer;
        public ContentControl Host { get; } = new();

        public void Refresh(MonitoringHub hub, AppSettings settings, AgentKind kind, ElementTheme theme)
        {
            var content = Build(hub, settings, kind, theme, this);
            if (content is not null) Host.Content = content;
        }
    }

    private static UIElement? Build(MonitoringHub hub, AppSettings s, AgentKind kind, ElementTheme theme, Live live)
    {
        var now = DateTimeOffset.Now;
        bool isCodex = kind == AgentKind.Codex;
        QuotaSnapshot? q = isCodex ? hub.Codex.Quota : hub.Claude.Quota;
        // O erro guardado é o original do provedor (JSON, inglês, exceção); na tela vai explicado.
        string? rawError = isCodex ? hub.Codex.LastError : hub.Claude.LastQuotaError;
        string? error = rawError is null ? null : AiErrorExplainer.QuotaError(isCodex ? AgentPrompt.Target.Codex : AgentPrompt.Target.Claude, rawError);
        int interval = isCodex ? s.CodexQuotaIntervalMin : s.ClaudeQuotaIntervalMin;

        bool accountBlocked = isCodex && Core.Ai.Codex.CodexQuotaText.Banner(q, now) is not null && q?.Access?.Blocks == true;
        var extras = isCodex ? q?.AdditionalWindows ?? [] : hub.Claude.UsageExtras;
        var shares = isCodex ? [] : hub.Claude.UsageBreakdown;
        var icon = isCodex ? hub.ViewModel.CodexIcon : hub.ViewModel.ClaudeIcon;
        string footer = FooterText(q, interval, isCodex);
        // Somente alterações na composição do menu exigem novos controles. Cada janela acompanha
        // seus próprios valores, inclusive o vencimento e a contagem regressiva sem nova amostra.
        if (!live.Layout.Changed([
            theme, kind, icon is not null, error, q?.PlanType, q?.Primary is not null, q?.Secondary is not null,
            q?.HasWindows != true && accountBlocked, extras.Count, q?.ResetCreditsAvailable, q?.CreditsText,
            _resetMessage, _resetRevision, isCodex ? null : hub.Claude.UsageExtraText,
            .. (q?.ResetCredits ?? []).Select(c => (object)(c, c.CanConsume(now))), .. shares
        ]))
        {
            int i = 0;
            if (q?.Primary is { } a) live.Rows[i++](a, now, accountBlocked);
            if (q?.Secondary is { } b) live.Rows[i++](b, now, accountBlocked);
            if (live.Rows.Count > i)
                foreach (var extra in extras) live.Rows[i++](extra, now, false);
            if (live.Footer is { } text && text.Text != footer) text.Text = footer;
            return null;
        }
        live.Rows.Clear();
        live.Footer = Caption(footer);

        // Largura fixa: o menu é dimensionado na abertura e atualizado a cada 5 s; conteúdo de largura variável ficaria cortado.
        var root = new StackPanel { Spacing = 12, RequestedTheme = theme, Width = ContentWidth };
        _accent = AccentBrush(theme != ElementTheme.Light);

        // Cabeçalho
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (icon is not null)
        {
            var logo = new Image { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
            ThemeIcon.SetSource(logo, icon);
            header.Children.Add(logo);
        }
        var titles = new StackPanel();
        titles.Children.Add(Text(isCodex ? global::WinStatusBar.Services.Localization.T("Cotas do Codex") : global::WinStatusBar.Services.Localization.T("Cotas do Claude"), "BodyStrongTextBlockStyle"));
        string plan = q?.PlanType is { Length: > 0 } p ? global::WinStatusBar.Services.Localization.F("Plano {0}", p) : isCodex ? global::WinStatusBar.Services.Localization.T("Plano não informado") : global::WinStatusBar.Services.Localization.T("Assinatura Claude (Claude Code e app)");
        titles.Children.Add(Caption(plan));
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        var openLabel = isCodex ? global::WinStatusBar.Services.Localization.T("Abrir Codex") : global::WinStatusBar.Services.Localization.T("Abrir Claude");
        var openContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        openContent.Children.Add(new FontIcon { Glyph = "\uE8A7", FontSize = 13 });
        openContent.Children.Add(new TextBlock { Text = global::WinStatusBar.Services.Localization.T("Abrir"), FontSize = 12 });
        var open = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = openContent, Padding = new Thickness(8, 5, 8, 5),
            VerticalAlignment = VerticalAlignment.Center, MinWidth = 0 });
        ToolTipService.SetToolTip(open, openLabel);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, openLabel);
        open.Click += (_, _) => WindowsLauncherService.AgentApp(isCodex);
        Grid.SetColumn(open, 2); header.Children.Add(open);
        root.Children.Add(header);

        // As conversas paradas pela cota e o Continuar pela API ficam no rodapé do menu (BarWindow.CreateQuotaFlyout).

        if (q?.Primary is null && q?.Secondary is null)
        {
            if (q?.HasQuotaDetails != true && (isCodex || hub.Claude.UsageExtras.Count == 0
                && hub.Claude.UsageBreakdown.Count == 0 && hub.Claude.UsageExtraText is null))
            {
                if (!accountBlocked) // só com o bloqueio, o aviso já diz o que se sabe
                    root.Children.Add(Text(error ?? global::WinStatusBar.Services.Localization.T("Aguardando o primeiro dado da conta…"), "BodyTextBlockStyle", wrap: true));
                root.Children.Add(live.Footer);
                return root;
            }
        }

        // Períodos principais e adicionais
        if (q?.Primary is { } p5) root.Children.Add(WindowBlock(live, p5, now, accountBlocked));
        if (q?.Secondary is { } p7) root.Children.Add(WindowBlock(live, p7, now, accountBlocked));
        if (extras.Count > 0)
        {
            root.Children.Add(Divider(theme));
            root.Children.Add(Text(global::WinStatusBar.Services.Localization.T("Outros limites da conta"), "BodyStrongTextBlockStyle"));
            foreach (var w in extras) root.Children.Add(WindowBlock(live, w, now, false, extra: true));
        }

        // Uso desta semana por produto (como a página de uso do claude.ai)
        if (shares.Count > 0)
        {
            root.Children.Add(Divider(theme));
            root.Children.Add(Text(global::WinStatusBar.Services.Localization.T("Uso desta semana por produto"), "BodyStrongTextBlockStyle"));
            foreach (var share in shares) root.Children.Add(ShareRow(share.Name, share.Percent));
        }

        // Resets e créditos
        root.Children.Add(Divider(theme));
        // Codex informa os créditos de reset; o Claude não informa nada à barra, então lá o título não sugere disponibilidade.
        root.Children.Add(Text(isCodex ? global::WinStatusBar.Services.Localization.T("Resets disponíveis") : "Redefinições", "BodyStrongTextBlockStyle"));
        if (isCodex)
        {
            if (q!.ResetCreditsAvailable is null) root.Children.Add(Caption(global::WinStatusBar.Services.Localization.T("Não informado pela conta nesta consulta.")));
            else if (q.ResetCreditsAvailable == 0) root.Children.Add(Caption(global::WinStatusBar.Services.Localization.T("Nenhum reset avulso disponível.")));
            else
            {
                root.Children.Add(Text(global::WinStatusBar.Services.Localization.F("{0} {1} — escolha abaixo qual usar", new object?[] {q.ResetCreditsAvailable,(q.ResetCreditsAvailable == 1 ? global::WinStatusBar.Services.Localization.T("reset disponível") : global::WinStatusBar.Services.Localization.T("resets disponíveis"))}), "BodyTextBlockStyle", wrap: true));
            }
            if (q.CreditsText is not null) root.Children.Add(Caption(q.CreditsText));
            var resetStatus = Caption(_resetMessage ?? global::WinStatusBar.Services.Localization.T("Escolha o crédito que deseja usar. Cada botão corresponde ao reset descrito acima dele."));
            foreach (var credit in q.ResetCredits.Where(c => c.Status is "available" or "unknown"))
            {
                var card = new StackPanel { Spacing = 5 };
                card.Children.Add(Text(credit.Title, "BodyStrongTextBlockStyle", wrap: true));
                if (!string.IsNullOrWhiteSpace(credit.Description)) card.Children.Add(Caption(credit.Description));
                card.Children.Add(Caption(credit.ExpiresAt is { } expires ? global::WinStatusBar.Services.Localization.F("Válido até {0:g}", expires.ToLocalTime()) : global::WinStatusBar.Services.Localization.T("Validade não informada")));
                var reset = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = global::WinStatusBar.Services.Localization.T("Usar este reset"), IsEnabled = credit.CanConsume(DateTimeOffset.UtcNow) && !_resetPending });
                if (string.IsNullOrWhiteSpace(credit.Id)) card.Children.Add(Caption(global::WinStatusBar.Services.Localization.T("A conta não informou o identificador deste crédito. Abra o painel oficial para usá-lo.")));
                reset.Click += async (_, _) =>
                {
                    if (_resetPending || credit.Id is not { } id) return;
                    // Confirmação no próprio cartão (uma janela de diálogo da barra ficaria invisível e travaria os cliques).
                    bool yes = await InlinePrompt.AskAsync(reset, global::WinStatusBar.Services.Localization.T("Usar este reset do Codex?"),
                        (string.IsNullOrWhiteSpace(credit.Description) ? "" : credit.Description + "\n\n") + global::WinStatusBar.Services.Localization.T("Será consumido somente este crédito. Não adiciona saldo de API."),
                        global::WinStatusBar.Services.Localization.T("Usar este reset"), maxWidth: ContentWidth);
                    if (!yes || _resetPending) return;
                    _resetPending = true; reset.IsEnabled = false;
                    if (!ResetAttempts.TryGetValue(id, out var attempt)) ResetAttempts[id] = attempt = Guid.NewGuid().ToString();
                    try
                    {
                        var executable = Core.Ai.Codex.CodexAppServerClient.FindCodexExecutable();
                        if (executable is null) { resetStatus.Text = global::WinStatusBar.Services.Localization.T("Codex não encontrado neste PC."); return; }
                        resetStatus.Text = global::WinStatusBar.Services.Localization.T("Solicitando o reset escolhido…");
                        var result = await new Core.Ai.Codex.CodexAppServerClient().QueryAsync(executable, TimeSpan.FromSeconds(45), CancellationToken.None, attempt, id);
                        _resetMessage = resetStatus.Text = result.Error ?? global::WinStatusBar.Services.Localization.T("Reset aplicado. Cotas atualizadas.");
                        if (result.Error is null || result.ResetDefinitive) ResetAttempts.Remove(id);
                        await hub.Codex.RefreshQuotaNowAsync(); // o resultado fica na linha de estado do menu (_resetMessage)
                    }
                    catch (Exception ex) { _resetMessage = resetStatus.Text = global::WinStatusBar.Services.Localization.T("Não foi possível concluir: ") + ex.Message; }
                    finally { _resetPending = false; _resetRevision++; }
                };
                card.Children.Add(reset); root.Children.Add(card);
            }
            if (q.ResetCreditsAvailable > 0 && q.ResetCredits.Count == 0)
                root.Children.Add(Caption(global::WinStatusBar.Services.Localization.T("A conta informa créditos, mas não seus identificadores. Abra o Codex para escolher um reset.")));
            if (q.ResetCredits.Count > 0 || _resetMessage is not null) root.Children.Add(resetStatus);

        }
        else
        {
            root.Children.Add(Caption(global::WinStatusBar.Services.Localization.T("O Claude não informa à barra se há redefinição avulsa. Quando houver, ela aparece no painel oficial com a data de expiração. Os períodos acima renovam sozinhos no horário indicado.")));
            var claudeReset = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = global::WinStatusBar.Services.Localization.T("Conferir no Claude ↗") });
            claudeReset.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(new Uri("https://claude.ai/settings/usage"));
            root.Children.Add(claudeReset);
            root.Children.Add(Caption(global::WinStatusBar.Services.Localization.T("Só abre o painel oficial; não usa redefinição nem ativa uso extra pago.")));
            if (hub.Claude.UsageExtraText is { } extra) root.Children.Add(Caption(extra));
        }

        if (error is not null) root.Children.Add(Caption(global::WinStatusBar.Services.Localization.T("Última tentativa: ") + error));
        root.Children.Add(live.Footer);
        return root;
    }

    private static string PeriodName(QuotaWindow w) => w.WindowMinutes switch
    {
        300 when w.Label == "5h" => global::WinStatusBar.Services.Localization.T("Janela de 5 horas"),
        10080 when w.Label == "7d" => global::WinStatusBar.Services.Localization.T("Semana (7 dias)"),
        _ => w.Label,
    };

    /// <summary>Aviso do bloqueio da conta do Codex: cinco linhas. O detalhe técnico fica só no registro (linha "Codex cota:").</summary>
    /// <summary>Aviso "O Codex está bloqueado pela conta" para o rodapé do menu da cota, na largura dada; null sem bloqueio.</summary>
    public static UIElement? BlockFooter(MonitoringHub hub, ElementTheme theme, double width)
        => Core.Ai.Codex.CodexQuotaText.CompactBanner(hub.Codex.Quota, DateTimeOffset.Now) is { } banner ? BlockBanner(banner, theme, width) : null;

    /// <summary>Duas linhas: o bloqueio com o motivo (negrito) e quando volta · de onde veio a informação.</summary>
    private static UIElement BlockBanner((string Headline, string Detail) banner, ElementTheme theme, double width)
    {
        var panel = new StackPanel { Spacing = 2 };
        foreach (var (line, style) in new[] { (banner.Headline, "BodyStrongTextBlockStyle"), (banner.Detail, "BodyTextBlockStyle") })
            panel.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, MaxWidth = width - 24, Style = (Style)Application.Current.Resources[style] });
        return new Border
        {
            Width = width,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(6),
            Background = WinStatusBar.Services.ThemeBrushes.ForTheme("SystemFillColorCautionBackgroundBrush", theme),
            Child = panel,
        };
    }

    private static UIElement WindowBlock(Live live, QuotaWindow initial, DateTimeOffset at, bool blocked, bool extra = false)
    {
        var panel = new StackPanel { Spacing = 4 };
        var top = new Grid { Width = ContentWidth, ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = Text("", "BodyTextBlockStyle");
        top.Children.Add(title);
        var value = Text("", "BodyStrongTextBlockStyle");
        Grid.SetColumn(value, 1);
        top.Children.Add(value);
        panel.Children.Add(top);
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4, Width = ContentWidth };
        if (_accent is not null) bar.Foreground = _accent;
        panel.Children.Add(bar);
        var usage = Caption("");
        panel.Children.Add(usage);
        var notice = Caption(global::WinStatusBar.Services.Localization.T("Há saldo nesta janela, mas o bloqueio da conta vale para todos os modelos"));
        var state = new Core.RenderState();

        void Update(QuotaWindow w, DateTimeOffset now, bool accountBlocked)
        {
            string name = extra ? w.Label : PeriodName(w);
            bool expired = w.IsExpired(now);
            string detail = expired ? global::WinStatusBar.Services.Localization.T("O período renovou depois do último dado; aguardando nova leitura.")
                : global::WinStatusBar.Services.Localization.F("{0}% usado · {1}", Math.Round(w.UsedPercent), Formatters.ResetTime(w.ResetsAt));
            bool warn = accountBlocked && !expired && w.UsedPercent < 100;
            if (!state.Changed([name, expired, w.UsedPercent, detail, warn])) return;
            title.Text = name;
            value.Text = expired ? "—" : global::WinStatusBar.Services.Localization.F("{0}% disponível", new object?[] {Math.Round(w.RemainingPercent)});
            bar.Value = expired ? 0 : w.UsedPercent;
            usage.Text = detail;
            if (warn && notice.Parent is null) panel.Children.Add(notice);
            else if (!warn && notice.Parent is not null) panel.Children.Remove(notice);
        }
        live.Rows.Add(Update);
        Update(initial, at, blocked);
        return panel;
    }

    /// <summary>Linha "Produto ▬▬▬▬ 87%": nome, barra fina na cor de destaque e percentual.</summary>
    private static UIElement ShareRow(string name, double percent)
    {
        var row = new Grid { Width = ContentWidth, ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        var label = Text(name, "BodyTextBlockStyle");
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = percent, Height = 4, VerticalAlignment = VerticalAlignment.Center };
        if (_accent is not null) bar.Foreground = _accent;
        var value = Caption($"{Math.Round(percent)}%");
        value.HorizontalAlignment = HorizontalAlignment.Right; value.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(bar, 1); Grid.SetColumn(value, 2);
        row.Children.Add(label); row.Children.Add(bar); row.Children.Add(value);
        return row;
    }

    private static string FooterText(QuotaSnapshot? q, int interval, bool isCodex)
    {
        string mode = interval <= 0 ? "tempo real" : $"a cada {interval} min";
        string source = q?.Primary?.Source ?? q?.Secondary?.Source ?? (isCodex ? global::WinStatusBar.Services.Localization.T("Codex") : global::WinStatusBar.Services.Localization.T("Conta Claude"));
        string when = q is null ? "—" : q.ObservedAt.ToLocalTime().ToString("HH:mm:ss");
        return global::WinStatusBar.Services.Localization.F("Fonte: {0} · último dado às {1} · atualização automática: {2}", new object?[] {source,when,mode});
    }

    private static TextBlock Text(string text, string style, bool wrap = false) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources[style],
        MaxWidth = ContentWidth,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        MaxWidth = ContentWidth,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Opacity = 0.78, // texto secundário que acompanha o tema (claro/escuro) do menu
        TextWrapping = TextWrapping.Wrap,
    };

    private static UIElement Divider(ElementTheme theme) => new Border
    {
        Height = 1,
        Background = WinStatusBar.Services.ThemeBrushes.ForTheme("DividerStrokeColorDefaultBrush", theme),
        Margin = new Thickness(0, 2, 0, 2),
    };
}

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinStatusBar.Core.Ai.Codex;
using WinStatusBar.Services;

namespace WinStatusBar.Views;

/// <summary>
/// Modelos da barra e do suplemento do Office, cotas e títulos de conversas.
/// </summary>
public sealed partial class SettingsWindow
{
    private enum Tone { Success, Critical, Caution, Neutral, Accent }

    /// <summary>Roda "Corrigir problemas" (pedido pelo menu "…" da barra).</summary>
    private Action? _startRepair;

    /// <summary>Abre a página Modelos e roda a correção dos problemas das IAs.</summary>
    public void StartRepair()
    {
        ShowPage("models");
        _startRepair?.Invoke();
    }

    /// <summary>Selo de estado em cor de tema ("ONLINE" verde, "FALHA" vermelho…), no padrão dos selos da barra.</summary>
    private static (Border Root, Action<Tone, string> Set) StatusBadge(bool large = false)
    {
        var text = new TextBlock { FontSize = large ? 14 : 11.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 40, VerticalAlignment = VerticalAlignment.Center };
        var icon = new FontIcon { FontSize = large ? 13 : 11, VerticalAlignment = VerticalAlignment.Center };
        var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = large ? 7 : 5 };
        stack.Children.Add(icon); stack.Children.Add(text);
        var root = new Border
        {
            CornerRadius = new CornerRadius(large ? 13 : 10), Padding = large ? new Thickness(12, 5, 14, 6) : new Thickness(9, 3, 10, 4), Child = stack,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        };
        void Set(Tone tone, string label)
        {
            text.Text = label;
            (string fg, string bg, string glyph) = tone switch
            {
                Tone.Success => ("SystemFillColorSuccessBrush", "SystemFillColorSuccessBackgroundBrush", ""),
                Tone.Critical => ("SystemFillColorCriticalBrush", "SystemFillColorCriticalBackgroundBrush", ""),
                Tone.Caution => ("SystemFillColorCautionBrush", "SystemFillColorCautionBackgroundBrush", ""),
                Tone.Accent => ("AccentTextFillColorPrimaryBrush", "SubtleFillColorSecondaryBrush", ""),
                _ => ("TextFillColorSecondaryBrush", "SystemFillColorNeutralBackgroundBrush", ""),
            };
            icon.Glyph = glyph;
            root.Background = ThemeBrushes.Get(bg);
            text.Foreground = icon.Foreground = ThemeBrushes.Get(fg);
        }
        Set(Tone.Neutral, "");
        return (root, Set);
    }

    private static Button BigButton(string label, bool accent)
    {
        var b = new Button { Content = label, MinWidth = 210, MinHeight = 40, Padding = new Thickness(20, 9, 20, 10), FontSize = 15 };
        if (accent && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style)) b.Style = (Style)style;
        return b;
    }

    private void BuildModelsPage()
    {
        var page = AddPage("models", Localization.T("Codex e modelos"),
            Localization.T("Verifique os modelos usados pela barra e pelo suplemento do Office."),
            "");
        page.Children.Add(TopicTitle(Localization.T("Modelos")));

        // ------------------------------------------------------------ listas de modelos (barra e Codex)
        var check = BigButton("Verificar e atualizar modelos", accent: true);
        var ring = new ProgressRing { IsActive = false, Width = 22, Height = 22, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        var checkRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        checkRow.Children.Add(check); checkRow.Children.Add(ring);
        var feedback = new TextBlock { Style = (Style)Root.Resources["SettingHelp"], TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var listsCard = new StackPanel { Spacing = 10, Padding = new Thickness(16, 14, 16, 16) };
        listsCard.Children.Add(new TextBlock
        {
            Style = (Style)Root.Resources["SettingHelp"], TextWrapping = TextWrapping.Wrap,
            Text = "Atualiza os modelos da barra e do suplemento do Office. A verificação do Gemini e do Copilot pode levar cerca de um minuto.",
        });
        listsCard.Children.Add(checkRow);
        listsCard.Children.Add(feedback);
        page.Children.Add(new Border { Style = (Style)Root.Resources["SettingsGroup"], Child = listsCard });
        // ------------------------------------------------------------ quando a cota do Codex acaba
        page.Children.Add(TopicTitle(Localization.T("Quando a cota do Codex acabar"), "Codex"));
        page.Children.Add(Group(
            Toggle(Localization.T("Continuar pela API"),
                Localization.T("Ligado (padrão), o menu da cota do Codex mostra as conversas paradas pela cota e o botão Continuar pela API, que retoma cada uma pela sua chave da OpenAI, fora do app do Codex. Desligado, a seção e o acompanhamento somem; continuações em andamento seguem até terminar."),
                s => s.CodexApiResumeEnabled, (s, v) => s.CodexApiResumeEnabled = v)));

        // ------------------------------------------------------------ títulos dos chats do ChatGPT
        page.Children.Add(GroupTitle(Localization.T("Títulos dos chats do ChatGPT e do Codex")));
        page.Children.Add(Group(
            Toggle(Localization.T("Renomear chats automaticamente"),
                Localization.T("A cada hora, a barra processa até 5 conversas do ChatGPT e do Codex que ainda precisam de um título no formato \"DD/MM/AAAA - Tema - Assunto\". Os pedidos ao serviço são espaçados. Se o serviço limitar as consultas, a rodada é interrompida. \"Renomear agora\" segue os mesmos limites."),
                s => s.ChatGptAutoTitles, (s, v) => s.ChatGptAutoTitles = v)));
        var renameNow = BigButton("Renomear agora", accent: false);
        var renameRing = new ProgressRing { IsActive = false, Width = 22, Height = 22, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        var renameStatus = new TextBlock { Style = (Style)Root.Resources["SettingHelp"], TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var renameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(16, 14, 16, 16) };
        renameRow.Children.Add(renameNow); renameRow.Children.Add(renameRing); renameRow.Children.Add(renameStatus);
        page.Children.Add(new Border { Style = (Style)Root.Resources["SettingsGroup"], Child = renameRow, Margin = new Thickness(0, 4, 0, 0) });
        renameNow.Click += async (_, _) =>
        {
            if (((App)Application.Current).ChatGptTitles is not { } titles) { renameStatus.Text = Localization.T("Ainda iniciando; tente em alguns segundos."); return; }
            renameNow.IsEnabled = false; renameRing.IsActive = true; renameRing.Visibility = Visibility.Visible;
            renameStatus.Text = Localization.T("Renomeando os chats fora do formato…");
            try
            {
                int n = await Task.Run(() => titles.RunOnceAsync());
                var retryAt = titles.RetryAtUtc;
                string count = Localization.F("{0} chat(s) renomeado(s).", new object?[] { n });
                renameStatus.Text = retryAt > DateTimeOffset.UtcNow
                    ? $"{count} {Localization.F("Próxima tentativa a partir de {0:g}.", retryAt.ToLocalTime())}"
                    : count;
            }
            catch (Exception ex) { renameStatus.Text = Localization.T("Não foi possível renomear: ") + ex.Message; }
            finally { renameNow.IsEnabled = true; renameRing.IsActive = false; renameRing.Visibility = Visibility.Collapsed; }
        };

        // ------------------------------------------------------------ corrigir problemas
        var repairAll = BigButton("Corrigir problemas", accent: false);
        var redoAll = BigButton("Refazer todas as ligações", accent: false);
        var repairRing = new ProgressRing { IsActive = false, Width = 22, Height = 22, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        var repairButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        repairButtons.Children.Add(repairAll); repairButtons.Children.Add(redoAll); repairButtons.Children.Add(repairRing);
        var repairStatus = new TextBlock { Style = (Style)Root.Resources["SettingHelp"], TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var repairResults = new StackPanel();
        var repairCard = new StackPanel { Spacing = 10, Padding = new Thickness(16, 14, 16, 16) };
        repairCard.Children.Add(new TextBlock
        {
            Style = (Style)Root.Resources["SettingHelp"], TextWrapping = TextWrapping.Wrap,
            Text = "Verifica as integrações da barra, o Ollama, o Lenovo Qira, o Gemini e o Copilot. Ao terminar, atualiza os modelos.",
        });
        var repairScroll = new ScrollViewer { Content = repairButtons, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Auto };
        repairCard.Children.Add(repairScroll);
        repairCard.Children.Add(repairStatus);
        repairCard.Children.Add(repairResults);
        var repairBorder = new Border { Style = (Style)Root.Resources["SettingsGroup"], Child = repairCard };
        page.Children.Add(TopicTitle(Localization.T("Corrigir problemas"), Localization.T("Reparos")));
        page.Children.Add(repairBorder);


        bool busy = false;
        TextBlock output = feedback; // onde aparece a mensagem do comando em andamento
        void SetBusy(bool on, string? message)
        {
            busy = on;
            check.IsEnabled = repairAll.IsEnabled = redoAll.IsEnabled = !on;
            ring.IsActive = on;
            ring.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (message is not null) { output.Text = message; output.Visibility = Visibility.Visible; }
        }

        async Task RunAsync(string working, string[] args, bool refreshBarLists, TextBlock? target = null)
        {
            if (busy) return;
            output = target ?? feedback;
            SetBusy(true, working);
            string message;
            try
            {
                // Lista da barra: níveis de pensamento dos modelos da OpenAI (do Codex instalado).
                if (refreshBarLists) await Task.Run(() => CodexModelLevels.RefreshNowAsync(CancellationToken.None));
                var result = await Task.Run(() => CodexIasComponent.RunAsync(args, CancellationToken.None));
                CodexIasComponent.NotifyModelsChanged();
                message = result.Mensagem;
            }
            catch (Exception ex) { message = "Falhou: " + ex.Message; }
            SetBusy(false, message);
        }

        async Task<bool> ConfirmAsync(string dialogTitle, string text, string action)
        {
            var dialog = new ContentDialog
            {
                Title = dialogTitle, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = action, CloseButtonText = "Cancelar", DefaultButton = ContentDialogButton.Close,
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme,
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }

        // ------------------------------------------------------------ corrigir problemas: execução e resultado
        FrameworkElement RepairRow(AiRepair.Step step)
        {
            var row = new Grid { Padding = new Thickness(0, 9, 0, 9), ColumnSpacing = 14 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = step.Area, Style = (Style)Root.Resources["SettingTitle"] });
            text.Children.Add(Help(step.Detail));
            row.Children.Add(text);
            var right = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var (b, set) = StatusBadge();
            switch (step.Outcome)
            {
                case AiRepair.Outcome.Ok: set(Tone.Success, "OK"); break;
                case AiRepair.Outcome.Fixed: set(Tone.Success, "CORRIGIDO"); break;
                case AiRepair.Outcome.NeedsYou: set(Tone.Caution, "PRECISA DE VOCÊ"); break;
                case AiRepair.Outcome.Failed: set(Tone.Critical, "FALHOU"); break;
                default: set(Tone.Neutral, "PULADO"); break;
            }
            right.Children.Add(b);
            Button? action = step.Action switch
            {
                "login-gemini" or "login-copilot" => new Button { Content = "Entrar" },
                "qira-ponte" => new Button { Content = "Ativar (administrador)" },
                { } a when a.StartsWith("verificar:", StringComparison.Ordinal) => new Button { Content = "Tentar de novo" },
                _ => null,
            };
            if (action is not null)
            {
                action.FontSize = 12; action.Padding = new Thickness(10, 4, 10, 5); action.HorizontalAlignment = HorizontalAlignment.Right;
                action.Click += async (_, _) =>
                {
                    switch (step.Action)
                    {
                        case "login-gemini": GeminiWebSession.ShowSignIn(); repairStatus.Text = "Entre na conta Google na janela que abriu e rode a correção de novo."; break;
                        case "login-copilot": CopilotWebSession.ShowSignIn(); repairStatus.Text = "Entre na conta Microsoft na janela que abriu e rode a correção de novo."; break;
                        case "qira-ponte":
                            if (!await ConfirmAsync("Ativar a ponte do Qira?",
                                    "A barra grava uma política do Windows que deixa o Lenovo Qira (QuantumAI.Hub) aceitar a conexão local da barra na porta 9339, só neste PC (páginas da internet não conseguem usá-la). O Windows vai pedir administrador. Se o Qira estiver aberto, ele é reiniciado.", "Ativar"))
                                return;
                            repairStatus.Text = await AiRepair.EnableQiraBridgeAsync();
                            break;
                        default: await RunAsync($"Verificando {step.Area} de novo…", ["--verificar", "--ia", step.Action!["verificar:".Length..]], refreshBarLists: false, repairStatus); break;
                    }
                    repairStatus.Visibility = Visibility.Visible;
                };
                right.Children.Add(action);
            }
            Grid.SetColumn(right, 1);
            row.Children.Add(right);
            return row;
        }

        async Task RunRepairAsync(bool force)
        {
            if (busy || AiRepair.Busy) return;
            if (force && !await ConfirmAsync("Refazer todas as ligações?",
                    "A barra reinicia as integrações e verifica os modelos. Respostas em andamento na barra podem ser interrompidas.", "Refazer"))
                return;
            busy = true;
            check.IsEnabled = repairAll.IsEnabled = redoAll.IsEnabled = false;
            repairRing.IsActive = true; repairRing.Visibility = Visibility.Visible;
            repairResults.Children.Clear();
            repairStatus.Visibility = Visibility.Visible;
            repairStatus.Text = force ? "Refazendo todas as ligações…" : "Conferindo…";
            List<AiRepair.Step>? steps = null;
            try { steps = await AiRepair.RunAsync(force, message => repairStatus.Text = message, CancellationToken.None); }
            catch (Exception ex) { repairStatus.Text = "A correção parou: " + ex.Message; App.Log("Correção das IAs: " + ex); }
            busy = false;
            check.IsEnabled = repairAll.IsEnabled = redoAll.IsEnabled = true;
            repairRing.IsActive = false; repairRing.Visibility = Visibility.Collapsed;
            if (steps is not null)
            {
                int fixedCount = steps.Count(s => s.Outcome == AiRepair.Outcome.Fixed), pending = steps.Count(s => s.Outcome == AiRepair.Outcome.NeedsYou),
                    failed = steps.Count(s => s.Outcome == AiRepair.Outcome.Failed);
                repairStatus.Text = $"Concluído às {DateTime.Now:HH:mm}: {fixedCount} {(fixedCount == 1 ? "item corrigido" : "itens corrigidos")}, {pending} {(pending == 1 ? "pendência sua" : "pendências suas")}, {failed} {(failed == 1 ? "falha" : "falhas")}.";
                // Primeiro o que pede atenção, depois o que foi corrigido e, por fim, o que estava em ordem.
                var order = steps.OrderBy(s => s.Outcome switch { AiRepair.Outcome.Failed => 0, AiRepair.Outcome.NeedsYou => 1, AiRepair.Outcome.Fixed => 2, AiRepair.Outcome.Ok => 3, _ => 4 }).ToList();
                for (int i = 0; i < order.Count; i++)
                {
                    if (i > 0) repairResults.Children.Add(new Border { Height = 1, Background = ThemeBrushes.Get("DividerStrokeColorDefaultBrush") });
                    repairResults.Children.Add(RepairRow(order[i]));
                }
            }
            else if (AiRepair.Busy) repairStatus.Text = "Uma correção já está em andamento.";
        }

        repairAll.Click += async (_, _) => await RunRepairAsync(force: false);
        redoAll.Click += async (_, _) => await RunRepairAsync(force: true);
        // Menu "…" da barra › Corrigir problemas das IAs: abre esta página e já roda a correção.
        _startRepair = () => { SelectTopic(repairBorder); repairBorder.StartBringIntoView(); _ = RunRepairAsync(force: false); };

        check.Click += async (_, _) => await RunAsync("Verificando… Gemini e Copilot são lidos dos próprios sites (pode levar cerca de 1 minuto).", ["--verificar"], refreshBarLists: true);
    }
}

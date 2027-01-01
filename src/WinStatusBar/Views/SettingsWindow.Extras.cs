using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinStatusBar.Clip;
using WinStatusBar.Core.Settings;
using WinStatusBar.Core.Ai.Codex.ApiResume;
using WinStatusBar.Core.Ai;
using Localization = WinStatusBar.Services.Localization;

namespace WinStatusBar.Views;

/// <summary>
/// Configurações montadas em código, no mesmo padrão visual das páginas do XAML (cartões com linhas "título + ajuda | controle"):
/// • Área de transferência: uso, privacidade, o que guardar e limites do histórico.
/// • Barra e aparência › Botões de atalho e Efeitos.
/// • Hardware › Painéis de detalhes.
/// • Chat da barra (a página inteira) e o editor da API própria, mostrado em "IAs e contas".
/// Cada alteração é salva e aplicada na hora.
/// </summary>
public sealed partial class SettingsWindow
{
    private TextBlock? _clipStats;
    private TextBlock? _historyFolderPath;
    private Action? _reloadCommandHotkey, _reloadApiProfiles;
    private readonly List<(Control Control, Func<AppSettings, object> Read)> _extras = new();
    private bool _extrasLoading;

    private void BuildExtraSettings()
    {
        _extrasLoading = true;
        BuildClipboardPage();
        BuildSensorSetup();
        BuildHardwareSensors();

        // Barra e aparência: os botões de atalho ficam logo abaixo dos itens da barra (antes eram uma página à parte).
        ShortcutsHost.Children.Add(GroupTitle(global::WinStatusBar.Services.Localization.T("Botões de atalho")));
        ShortcutsHost.Children.Add(Help(Localization.T("Arraste a alça para ordenar os botões e use os interruptores para escolher quais aparecem à direita da barra.")));
        ShortcutsHost.Children.Add(BuildShortcutSettings());

        AppearancePage.Children.Add(GroupTitle(global::WinStatusBar.Services.Localization.T("Efeitos")));
        AppearancePage.Children.Add(Group(
            Toggle(global::WinStatusBar.Services.Localization.T("Brilho no agente em atividade"), global::WinStatusBar.Services.Localization.T("Um brilho arco-íris circula pelo contorno do módulo do agente e da barra de pergunta enquanto eles trabalham: linha fina na borda e halo suave por fora. Respeita a opção de animações do Windows."),
                s => s.AgentGlow, (s, v) => s.AgentGlow = v),
            Toggle(global::WinStatusBar.Services.Localization.T("Linha de separação no fundo adaptativo"), global::WinStatusBar.Services.Localization.T("Linha de 1 pixel, bem sutil, entre a barra e a janela maximizada. Some na área de trabalho e com janelas menores."),
                s => s.AdaptiveDivider, (s, v) => s.AdaptiveDivider = v)));

        // Hardware: os painéis de detalhes abrem a página (são o que mais se usa); drivers e frequências ficam em "Avançado".
        DetailPanelsHost.Children.Add(GroupTitle(global::WinStatusBar.Services.Localization.T("Painéis de detalhes")));
        DetailPanelsHost.Children.Add(Group(
            Toggle(global::WinStatusBar.Services.Localization.T("Abrir painel ao clicar"), global::WinStatusBar.Services.Localization.T("Clique em CPU, RAM, GPU ou rede para ver gráficos e detalhes. Desligado, a barra mostra só a dica ao passar o mouse."),
                s => s.DetailPanels, (s, v) => s.DetailPanels = v),
            Toggle(global::WinStatusBar.Services.Localization.T("Aplicativos no painel da memória"), "Lista os aplicativos abertos, agrupados como no Gerenciador de Tarefas, com a memória e o uso da CPU de cada um.", s => s.CpuPanelApps, (s, v) => s.CpuPanelApps = v),
            Toggle(global::WinStatusBar.Services.Localization.T("Permitir finalizar tarefas"), global::WinStatusBar.Services.Localization.T("Mostra o botão \"Finalizar tarefa\". O app recebe primeiro o pedido de fechar; o encerramento forçado só é oferecido se ele não responder."),
                s => s.AllowEndTask, (s, v) => s.AllowEndTask = v)));

        SystemExtras.Children.Add(GroupTitle(Localization.T("Cópia das preferências")));
        SystemExtras.Children.Add(Group(
            Toggle(global::WinStatusBar.Services.Localization.T("Guardar preferências no OneDrive"), global::WinStatusBar.Services.Localization.T("A instalação limpa restaura o arquivo comum do OneDrive pessoal (WinStatusBar\\configuracoes.json). Cada PC mantém também as duas últimas versões em Preferencias. As chaves de API ficam neste PC."),
                s => s.SyncSettings, (s, v) => s.SyncSettings = v)));
        SystemExtras.Children.Add(_cloudBackupWarning);
        UpdateCloudWarning();
        BuildOrganizedPages();
        BuildCommandSettings();
        BuildCustomApiEditor();
        // Cotas e tarefas › Tarefa na barra: progresso estimado e resumo, no mesmo cartão do título e da tarefa em destaque.
        foreach (var row in new[]
        {
            Toggle("Estimar progresso quando não houver plano", "Mostra ~% no círculo usando etapas observadas, como leitura, edição e testes. É uma aproximação de baixa confiança; não avança pelo tempo. Um plano explícito sempre tem prioridade.", s => s.EstimateProgressWithoutPlan, (s, v) => s.EstimateProgressWithoutPlan = v),
            Toggle("Resumo automático do andamento", "Gera uma síntese da tarefa selecionada em chamadas separadas à IA. Usa a autenticação e as cotas existentes; não altera a conversa original.",
                s => s.TaskBriefingEnabled, (s,v) => s.TaskBriefingEnabled = v),
            Choice("Intervalo mínimo entre resumos", "Deduz de novo só quando a conversa mudou e ficou parada, até 12 vezes por conversa. Intervalos maiores reduzem chamadas à IA.",
                [("5 minutos",300), ("10 minutos",600), ("15 minutos",900), ("30 minutos",1800)],
                s => s.TaskBriefingIntervalSeconds, (s,v) => s.TaskBriefingIntervalSeconds = v),
        })
        {
            TaskFollowHost.Children.Add(Divider());
            TaskFollowHost.Children.Add(row);
        }
        FinishOrganizedPages();
        BuildAdditionalAiAccounts();
        _extrasLoading = false;
    }

    /// <summary>Pasta do histórico: padrão no OneDrive pessoal (sincroniza e sobrevive à formatação), ou outra escolhida.</summary>
    private Grid HistoryFolderRow()
    {
        string Current() => string.IsNullOrWhiteSpace(S.CommandHistoryFolder) ? WinStatusBar.Services.ConversationStore.DefaultFolder : S.CommandHistoryFolder;
        var path = new TextBlock { Text = Current(), TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = WinStatusBar.Services.ThemeBrushes.Get("TextFillColorSecondaryBrush") };
        _historyFolderPath = path;
        var open = new Button { Content = global::WinStatusBar.Services.Localization.T("Abrir") };
        var change = new Button { Content = global::WinStatusBar.Services.Localization.T("Alterar…") };
        var reset = new Button { Content = global::WinStatusBar.Services.Localization.T("Padrão") };
        open.Click += (_, _) =>
        {
            try { Directory.CreateDirectory(Current()); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{Current()}\"") { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { App.Log("Pasta do histórico: " + ex.Message); }
        };
        change.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            Commit(s => s.CommandHistoryFolder = folder.Path);
            path.Text = Current();
        };
        reset.Click += (_, _) => { Commit(s => s.CommandHistoryFolder = string.Empty); path.Text = Current(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(open); buttons.Children.Add(change); buttons.Children.Add(reset);
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(path); panel.Children.Add(buttons);
        return Row(global::WinStatusBar.Services.Localization.T("Pasta do histórico"), global::WinStatusBar.Services.Localization.T("Por padrão no seu OneDrive pessoal: sincroniza entre PCs e volta depois de formatar. Nada é enviado para outro lugar."), panel);
    }

    private void CancelHotkeyRecording() => _reloadCommandHotkey?.Invoke();

    /// <summary>Captura por até 15 s, exclusivamente enquanto o botão e a janela têm foco.</summary>
    private Grid HotkeyRow()
    {
        string Label(string combo)
        {
            string label = WinStatusBar.Services.GlobalHotkey.Format(combo);
            return label.Length == 0 ? Localization.T("Desativado") : label.Replace("Space", Localization.T("Espaço"));
        }
        var current = new TextBlock { Text = Label(S.CommandHotkey), TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var record = new Button { Content = Localization.T("Gravar") };
        var off = new Button { Content = Localization.T("Desativar") };
        int recording = 0;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(15);
        timer.IsRepeating = false;
        _reloadCommandHotkey = () =>
        {
            recording++;
            timer.Stop();
            _app.CommandHotkey?.CancelRecording();
            record.Content = Localization.T("Gravar");
            current.Text = Label(S.CommandHotkey);
        };
        void CancelIfRecording()
        {
            if (timer.IsRunning) CancelHotkeyRecording();
        }
        timer.Tick += (_, _) => CancelHotkeyRecording();
        Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) CancelIfRecording(); };
        Closed += (_, _) => CancelIfRecording();
        record.LostFocus += (_, _) => CancelIfRecording();
        record.Unloaded += (_, _) => CancelIfRecording();
        record.Click += (_, _) =>
        {
            if (timer.IsRunning) { CancelHotkeyRecording(); return; }
            var hotkey = _app.CommandHotkey;
            nint owner = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hotkey is null || owner == 0 || Interop.Win32.GetForegroundWindow() != owner || !record.Focus(FocusState.Programmatic)) return;
            int request = ++recording;
            long deadline = Environment.TickCount64 + 15000;
            current.Text = Localization.T("Pressione o atalho… (Esc cancela)");
            record.Content = Localization.T("Cancelar");
            timer.Start();
            hotkey.Record(owner, deadline, combo => DispatcherQueue.TryEnqueue(() =>
            {
                if (request != recording) return;
                CancelHotkeyRecording();
                if (combo is null || _closingForExit || _visiblePage != "command" || !record.IsLoaded ||
                    record.FocusState == FocusState.Unfocused || Interop.Win32.GetForegroundWindow() != owner ||
                    Environment.TickCount64 >= deadline) return;
                if (combo.Length == 0)
                {
                    current.Text = Localization.T("Atalho reservado ou inválido. Tente F9 ou Ctrl+Espaço.");
                    return;
                }
                Commit(s => s.CommandHotkey = combo);
                current.Text = Label(S.CommandHotkey);
            }));
        };
        off.Click += (_, _) => { CancelHotkeyRecording(); Commit(s => s.CommandHotkey = string.Empty); current.Text = Label(S.CommandHotkey); };
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(current);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(record); buttons.Children.Add(off); panel.Children.Add(buttons);
        return Row(Localization.T("Atalho para abrir"), Localization.T("Abre a barra de comando com o cursor pronto para digitar, de qualquer lugar. Padrão: Alt+Espaço (no lugar do menu da janela do Windows)."), panel);
    }

    /// <summary>
    /// Campo de atalho gravado pelas teclas: com o campo em foco, a combinação pressionada (Ctrl, Alt, Shift e uma tecla)
    /// vira o texto. Backspace ou Delete limpam; Tab segue para o próximo campo; nada é digitado letra a letra.
    /// </summary>
    private static TextBox ShortcutBox(string current, Action<string> save)
    {
        var box = new TextBox { Text = current, PlaceholderText = Localization.T("Clique e pressione o atalho"), IsSpellCheckEnabled = false };
        ToolTipService.SetToolTip(box, Localization.T("Clique aqui e pressione a combinação (ex.: Ctrl+Shift+F9). Backspace limpa."));
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Tab) return;
            e.Handled = true;
            static bool Down(Windows.System.VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            bool ctrl = Down(Windows.System.VirtualKey.Control), alt = Down(Windows.System.VirtualKey.Menu), shift = Down(Windows.System.VirtualKey.Shift);
            if (e.Key is Windows.System.VirtualKey.Back or Windows.System.VirtualKey.Delete && !(ctrl || alt || shift)) { box.Text = string.Empty; save(string.Empty); return; }
            if (WinStatusBar.Services.VoiceShortcut.Format(ctrl, alt, shift, (int)e.Key) is not { } combo) return;
            box.Text = combo; box.SelectionStart = combo.Length; save(combo);
        };
        // Colar ou texto vindo de fora das teclas: o campo só aceita o que a gravação escreveu.
        box.Paste += (_, e) => e.Handled = true;
        return box;
    }

    /// <summary>
    /// Chat da barra: o chat e o atalho, como cada conversa nova começa, as permissões (todas num grupo só: edição de
    /// arquivos, acesso ao PC e conectores), o histórico e a voz dos aplicativos oficiais.
    /// </summary>
    private void BuildCommandSettings()
    {
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock { Text = Localization.T("Chat e voz"), Style = (Style)Root.Resources["PageTitle"] });
        header.Children.Add(Help(global::WinStatusBar.Services.Localization.T("Ajuste os atalhos, o início das conversas e o histórico do chat.")));
        CommandPage.Children.Add(header);
        var previewChat = new Button { Content = Localization.T("Abrir o chat agora"), HorizontalAlignment = HorizontalAlignment.Left };
        previewChat.Click += (_, _) => (_app.Bars.FirstOrDefault(b => b.ContainsCursor()) ?? _app.Bars.FirstOrDefault())?.FocusCommandBar();
        CommandPage.Children.Add(TopicStart(previewChat, Localization.T("Conversas")));

        CommandPage.Children.Add(GroupTitle(Localization.T("Chat")));
        CommandPage.Children.Add(Group(
            Toggle(Localization.T("Mostrar o chat na barra"), global::WinStatusBar.Services.Localization.T("Caixa no centro da barra. Ao clicar, escolha Claude Code, Codex, IA local ou a sua API, além do modelo e do esforço. Enter envia e a resposta aparece no balão."),
                s => s.CommandBar, (s, v) => s.CommandBar = v),
            HotkeyRow()));

        CommandPage.Children.Add(GroupTitle(Localization.T("Novas conversas")));
        CommandPage.Children.Add(Group(
            Toggle(global::WinStatusBar.Services.Localization.T("Pesquisa na web ligada por padrão"), global::WinStatusBar.Services.Localization.T("Inicie novas conversas com a busca na web ativa. Você pode desligá-la no chat."),
                s => s.CommandWebDefault, (s, v) => s.CommandWebDefault = v),
            Toggle("Usar o contexto da tela por padrão", Localization.T("Ao abrir o chat, leva junto a janela em uso: o texto selecionado, o documento ou a planilha abertos (mesmo sem salvar) e, no navegador, o endereço e o texto da página. Tudo aparece em etiquetas removíveis; o botão Contexto do chat liga ou desliga em cada conversa."),
                s => s.CommandDetectActiveFile, (s, v) => s.CommandDetectActiveFile = v),
            Toggle("Consultar IAs auxiliares em Escolha por mim", "Para escolher o destino, até quatro IAs podem receber o início da pergunta digitada e a quantidade de anexos manuais. O contexto da janela e os anexos ficam só com a IA escolhida. Desative para escolher pela disponibilidade, sem enviar a pergunta a auxiliares.",
                s => s.CommandAutoAssistants, (s, v) => s.CommandAutoAssistants = v),
            Toggle("Respostas organizadas", "Pede à IA, na primeira mensagem de cada conversa, título quando a resposta é longa, passos numerados, termos-chave em negrito e uma nota final quando houver ressalva. Desligado, a IA responde no formato dela.",
                s => s.CommandFormatHint, (s, v) => s.CommandFormatHint = v)));

        var permissions = _organizedPages["permissions"];
        permissions.Children.Add(TopicTitle(Localization.T("Permissões"), Localization.T("Acesso ao PC")));
        permissions.Children.Add(Group(
            Toggle("Permitir edição de arquivos por padrão", "Inicie novas conversas com a edição de arquivos ativa. Você pode mudar essa opção no chat.",
                s => s.CommandAllowEditsDefault, (s, v) => s.CommandAllowEditsDefault = v),
            Toggle(Localization.T("Permitir acesso amplo ao PC e à rede"), Localization.T("Deixa o chat agir no PC a seu pedido: aplicativos, janelas, arquivos e pastas (locais e de rede), comandos, scripts e dispositivos acessíveis. Vale para todas as IAs, com o lápis de edição ligado."),
                s => s.ContextActionsEnabled, (s, v) => s.ContextActionsEnabled = v),
            Help(Localization.T("O conteúdo usado na tarefa pode ser enviado à IA escolhida. As permissões da sua conta do Windows e da rede continuam valendo, e o acesso de administrador pede sua autorização (UAC). Desligue para impedir novas ações; use Parar para interromper a tarefa atual.")),
            ConnectorsAccessRow()));
        permissions.Children.Add(AllowedConnectorsGroup());

        CommandPage.Children.Add(TopicTitle(Localization.T("Histórico")));
        CommandPage.Children.Add(Group(
            Toggle(global::WinStatusBar.Services.Localization.T("Guardar histórico de conversas"), global::WinStatusBar.Services.Localization.T("O botão de relógio abre o histórico. O executor também guarda modelos de etapas sem parâmetros, separados por destino e pasta. Desligar suspende esse aprendizado. Apagar todas as conversas também limpa esses modelos."),
                s => s.CommandSaveHistory, (s, v) => s.CommandSaveHistory = v),
            Toggle("Usar IA para resumir o histórico", "Permite enviar trechos da conversa ao mesmo serviço após uma pausa. Pode consumir cota ou créditos, até três chamadas extras por conversa aberta. Desativado, o resumo é montado no PC.",
                s => s.CommandAiHistorySummary, (s, v) => s.CommandAiHistorySummary = v),
            HistoryFolderRow(),
            Toggle(global::WinStatusBar.Services.Localization.T("Registrar no histórico do app Claude"), global::WinStatusBar.Services.Localization.T("Ao terminar, a conversa do Claude Code é importada pelo app Claude e aparece no histórico dele."),
                s => s.CommandClaudeHistory, (s, v) => s.CommandClaudeHistory = v)));

        CommandPage.Children.Add(TopicTitle(Localization.T("Voz nos aplicativos oficiais"), Localization.T("Voz")));
        CommandPage.Children.Add(Help(Localization.T("Use a mesma combinação de voz do aplicativo oficial. A barra só envia o atalho se confirmar o aplicativo em primeiro plano. Se tiver dúvida, deixe o campo vazio e use o botão de ondas no aplicativo.")));
        var chatGptVoice = ShortcutBox(S.CommandChatGptVoiceHotkey, v => Commit(s => s.CommandChatGptVoiceHotkey = v));
        var claudeVoice = ShortcutBox(S.CommandClaudeVoiceHotkey, v => Commit(s => s.CommandClaudeVoiceHotkey = v));
        _extras.Add((chatGptVoice, s => s.CommandChatGptVoiceHotkey));
        _extras.Add((claudeVoice, s => s.CommandClaudeVoiceHotkey));
        CommandPage.Children.Add(Group(
            Row(Localization.T("Atalho de voz do ChatGPT"), null, chatGptVoice),
            Row(Localization.T("Atalho de voz do Claude"), Localization.T("Se o aplicativo do Claude oferecer um atalho de voz."), claudeVoice)));
    }

    /// <summary>
    /// APIs próprias (várias): seletor + Adicionar/Remover; os campos editam a API escolhida, e a chave vai para o Cofre de
    /// Credenciais do Windows. O cartão é mostrado em "IAs e contas".
    /// </summary>
    private void BuildCustomApiEditor()
    {
        WinStatusBar.Services.AdditionalAiAccounts.MigrateCustom(S);
        var profiles = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Nenhuma API cadastrada" };
        var addApi = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = "Adicionar" });
        var removeApi = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = "Remover" });
        bool loadingProfiles = false;
        var kind = new ComboBox { Style = (Style)Root.Resources["SettingChoice"] };
        kind.Items.Add(new ComboBoxItem { Content = global::WinStatusBar.Services.Localization.T("Compatível com OpenAI"), Tag = "openai" });
        kind.Items.Add(new ComboBoxItem { Content = "Anthropic", Tag = "anthropic" });
        kind.SelectedIndex = S.ApiKind == "anthropic" ? 1 : 0;

        var key = new PasswordBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var keyStatus = Help("");
        var modelChoices = new ComboBox { PlaceholderText = "Modelos retornados pela API", DisplayMemberPath = "Label", MinWidth = 240, Visibility = Visibility.Collapsed };
        int profileRevision = 0;
        void RefreshKeyPlaceholder() => key.PlaceholderText = WinStatusBar.Services.AdditionalAiAccounts.ActiveKey(S) is not null ? global::WinStatusBar.Services.Localization.T("Chave salva (digite para trocar)") : "sk-…";
        void RefreshApiState() => keyStatus.Text = "Endpoint: " + (string.IsNullOrWhiteSpace(S.ApiBaseUrl) ? "não configurado" : S.ApiBaseUrl)
            + " · Chave: " + (ApiCredentials.Status(S.ApiCredentialResource, S.ApiKind, S.ApiBaseUrl) switch
            {
                ApiCredentials.State.Available => "salva (validade não verificada)",
                ApiCredentials.State.NeedsBinding => "confira a URL e salve a chave novamente para autorizar este endereço e tipo",
                ApiCredentials.State.Unavailable => "cofre indisponível, tente novamente",
                _ => "ausente"
            })
            + " · Modelo: " + (string.IsNullOrWhiteSpace(S.ApiDefaultModel) ? "automático (primeiro do catálogo)" : S.ApiDefaultModel);
        void EditEndpoint(AppSettings s, string url, string type)
        {
            if (!ApiCredentials.IsCustom(s.ApiCredentialResource)) return;
            if (ApiCredentials.IsOpenAi(s.ApiKind, s.ApiBaseUrl)) OpenAiApiKey.RetireLegacy();
            s.ApiKind = type;
            s.ApiBaseUrl = url;
            s.ApiCredentialEndpoint = string.Empty;
            WinStatusBar.Services.AdditionalAiAccounts.SaveCustom(s);
            profileRevision++;
            key.Password = string.Empty;
            modelChoices.ItemsSource = null;
            modelChoices.Visibility = Visibility.Collapsed;
            RefreshKeyPlaceholder(); RefreshApiState();
        }
        kind.SelectionChanged += (_, _) =>
        {
            if (!loadingProfiles && kind.SelectedItem is ComboBoxItem { Tag: string k } && k != S.ApiKind)
                Commit(s => EditEndpoint(s, s.ApiBaseUrl, k));
        };
        void LoadProfiles()
        {
            // Uma chave digitada ou uma consulta em andamento pertence apenas ao perfil anterior.
            profileRevision++;
            loadingProfiles = true;
            key.Password = string.Empty;
            modelChoices.ItemsSource = null;
            modelChoices.Visibility = Visibility.Collapsed;
            profiles.Items.Clear();
            foreach (var api in S.CustomApis.Where(a => ApiCredentials.IsCustom(a.Resource)))
            {
                var item = new ComboBoxItem { Content = string.IsNullOrWhiteSpace(api.Name) ? "API sem nome" : api.Name, Tag = api };
                profiles.Items.Add(item);
                if (WinStatusBar.Services.AdditionalAiAccounts.CustomActive(S) && api.Resource == S.ApiCredentialResource) profiles.SelectedItem = item;
            }
            removeApi.IsEnabled = profiles.SelectedItem is not null;
            kind.SelectedIndex = S.ApiKind == "anthropic" ? 1 : 0;
            loadingProfiles = false;
            RefreshKeyPlaceholder(); RefreshApiState();
        }
        _reloadApiProfiles = () =>
        {
            WinStatusBar.Services.AdditionalAiAccounts.MigrateCustom(S);
            LoadProfiles();
        };
        profiles.SelectionChanged += (_, _) =>
        {
            if (loadingProfiles || profiles.SelectedItem is not ComboBoxItem { Tag: WinStatusBar.Core.Settings.CustomApi api }) return;
            Commit(s => WinStatusBar.Services.AdditionalAiAccounts.ActivateCustom(s, api));
            LoadExtraValues(); LoadProfiles();
        };
        addApi.Click += (_, _) =>
        {
            Commit(s =>
            {
                var api = new WinStatusBar.Core.Settings.CustomApi { Name = "Nova API", Resource = "WinStatusBar.CommandApi." + Guid.NewGuid().ToString("N")[..8] };
                WinStatusBar.Services.AdditionalAiAccounts.SaveCustom(s);
                s.CustomApis.Add(api);
                WinStatusBar.Services.AdditionalAiAccounts.ActivateCustom(s, api);
            });
            LoadExtraValues(); LoadProfiles();
        };
        removeApi.Click += async (_, _) =>
        {
            if (profiles.SelectedItem is not ComboBoxItem { Tag: WinStatusBar.Core.Settings.CustomApi api }) return;
            int revision = profileRevision;
            var confirm = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "Remover API",
                Content = $"Remover \"{(string.IsNullOrWhiteSpace(api.Name) ? "API sem nome" : api.Name)}\" e apagar a chave dela do Cofre do Windows?",
                PrimaryButtonText = "Remover", CloseButtonText = "Cancelar", DefaultButton = ContentDialogButton.Close };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary || revision != profileRevision) return;
            Commit(s =>
            {
                if (!ApiCredentials.IsCustom(api.Resource)) return;
                if (ApiCredentials.IsOpenAi(api.Kind, api.BaseUrl)) OpenAiApiKey.RetireLegacy();
                WinStatusBar.Services.ApiKeyStore.Set(null, api.Resource);
                ApiProfiles.Remove(s, api);
            });
            LoadExtraValues(); LoadProfiles();
        };
        var profilePanel = new StackPanel { Spacing = 8 };
        profilePanel.Children.Add(profiles);
        var profileButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        profileButtons.Children.Add(addApi); profileButtons.Children.Add(removeApi);
        profilePanel.Children.Add(profileButtons);

        var save = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = "Salvar chave" });
        var remove = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = Localization.T("Remover chave") });
        var verify = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = "Verificar e listar modelos" });
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(key.Password)) return;
            if (!ApiCredentials.IsCustom(S.ApiCredentialResource)) { keyStatus.Text = "Selecione ou adicione uma API própria."; return; }
            if (ApiCredentials.Endpoint(S.ApiBaseUrl) is null) { keyStatus.Text = "Informe uma URL HTTPS sem usuário, consulta ou fragmento. HTTP só é aceito em loopback."; return; }
            Commit(s =>
            {
                if (ApiCredentials.IsOpenAi(s.ApiKind, s.ApiBaseUrl)) OpenAiApiKey.RetireLegacy();
                WinStatusBar.Services.ApiKeyStore.Set(key.Password, s.ApiCredentialResource, s.ApiKind, s.ApiBaseUrl);
                profileRevision++;
                s.ApiCredentialEndpoint = s.ApiBaseUrl;
                key.Password = string.Empty;
                WinStatusBar.Services.AdditionalAiAccounts.SaveCustom(s);
            });
            RefreshKeyPlaceholder(); RefreshApiState();
        };
        remove.Click += (_, _) =>
        {
            Commit(s =>
            {
                if (!ApiCredentials.IsCustom(s.ApiCredentialResource)) return;
                if (ApiCredentials.IsOpenAi(s.ApiKind, s.ApiBaseUrl)) OpenAiApiKey.RetireLegacy();
                WinStatusBar.Services.ApiKeyStore.Set(null, s.ApiCredentialResource);
                s.ApiCredentialEndpoint = string.Empty;
                profileRevision++;
            });
            RefreshKeyPlaceholder(); RefreshApiState();
        };
        verify.Click += async (_, _) =>
        {
            RefreshApiState();
            if (ApiCredentials.Endpoint(S.ApiBaseUrl) is null) { keyStatus.Text += "\nInforme uma URL HTTPS válida ou HTTP em loopback."; return; }
            int revision = profileRevision;
            var api = S;
            string url = api.ApiBaseUrl, kindAtStart = api.ApiKind, resource = api.ApiCredentialResource;
            bool StillCurrent() => revision == profileRevision && S.ApiBaseUrl == url && S.ApiKind == kindAtStart && S.ApiCredentialResource == resource;
            verify.IsEnabled = false; modelChoices.ItemsSource = null;
            try
            {
                var catalog = await WinStatusBar.Core.Ai.AgentPrompt.CatalogAsync(WinStatusBar.Core.Ai.AgentPrompt.Target.Api,
                    WinStatusBar.Services.AdditionalAiAccounts.ActiveConfig(api), CancellationToken.None);
                if (!StillCurrent()) return;
                modelChoices.ItemsSource = catalog.Models;
                modelChoices.Visibility = catalog.Models.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                modelChoices.SelectedItem = catalog.Models.FirstOrDefault(m => m.Id == S.ApiDefaultModel);
                keyStatus.Text += "\n" + ((catalog.Error is { } apiError ? WinStatusBar.Core.Ai.AiErrorExplainer.Explain(WinStatusBar.Core.Ai.AgentPrompt.Target.Api, apiError).Message : null) ?? (catalog.Models.Count > 0 ? "Conexão aceita: escolha o modelo padrão na lista. Isso não confirma créditos ou permissão de geração." : "Nenhum modelo retornado pelo serviço."));
            }
            catch (Exception ex) { if (StillCurrent()) keyStatus.Text += "\n" + WinStatusBar.Core.Ai.AiErrorExplainer.Explain(WinStatusBar.Core.Ai.AgentPrompt.Target.Api, ex.Message).Message; }
            finally { verify.IsEnabled = true; }
        };
        modelChoices.SelectionChanged += (_, _) => { if (modelChoices.SelectedItem is WinStatusBar.Core.Ai.AgentPrompt.ModelOption m) { Commit(s => { s.ApiDefaultModel = m.Id; WinStatusBar.Services.AdditionalAiAccounts.SaveCustom(s); }); LoadExtraValues(); RefreshApiState(); } };
        // Chave: a caixa na coluna da direita; ações, modelos e estado ocupam a largura toda logo abaixo (antes ficava tudo espremido à direita).
        var keyActions = new StackPanel { Spacing = 8, Margin = new Thickness(16, 0, 16, 14) };
        var keyButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        keyButtons.Children.Add(save); keyButtons.Children.Add(remove); keyButtons.Children.Add(verify);
        keyActions.Children.Add(keyButtons); keyActions.Children.Add(modelChoices); keyActions.Children.Add(keyStatus);
        var keyBlock = new StackPanel();
        keyBlock.Children.Add(Row(global::WinStatusBar.Services.Localization.T("Chave da API"), global::WinStatusBar.Services.Localization.T("Fica no Cofre de Credenciais do Windows, nunca nas configurações nem nos logs."), key));
        keyBlock.Children.Add(keyActions);
        LoadProfiles();

        _apiSettingsPage.Children.Add(Group(
            Row("API", "Cada API cadastrada aparece no seletor do chat com o próprio nome e guarda a própria chave. Os campos abaixo editam a API escolhida.", profilePanel),
            Text(global::WinStatusBar.Services.Localization.T("Nome"), global::WinStatusBar.Services.Localization.T("Como a API aparece no balão de seleção."), "OpenRouter, Groq, Azure…", s => s.ApiName, (s, v) => { s.ApiName = v; WinStatusBar.Services.AdditionalAiAccounts.SaveCustom(s); }),
            Row(Localization.T("Tipo de API"), global::WinStatusBar.Services.Localization.T("OpenAI cobre a maioria dos serviços (OpenAI, OpenRouter, Groq, Mistral, LM Studio…)."), kind),
            Text(Localization.T("Endereço do serviço (URL)"), global::WinStatusBar.Services.Localization.T("Ex.: https://api.openai.com/v1 · https://openrouter.ai/api/v1 · https://api.anthropic.com"), "https://…/v1", s => s.ApiBaseUrl, (s, v) => EditEndpoint(s, v, s.ApiKind)),
            keyBlock,
            Text(global::WinStatusBar.Services.Localization.T("Modelo padrão"), global::WinStatusBar.Services.Localization.T("Opcional. Em branco, o balão usa o primeiro modelo da lista do serviço."), "gpt-…", s => s.ApiDefaultModel, (s, v) => { s.ApiDefaultModel = v; WinStatusBar.Services.AdditionalAiAccounts.SaveCustom(s); })));

        // Voltar à API própria anterior: um link discreto no fim do cartão (antes era um botão solto num cartão sem título).
        var restore = new HyperlinkButton { Content = Localization.T("Voltar à API própria anterior"), Padding = new Thickness(0) };
        var restored = Help("");
        restored.Visibility = Visibility.Collapsed;
        restore.Click += (_, _) =>
        {
            bool ok = false;
            Commit(s => ok = WinStatusBar.Services.AdditionalAiAccounts.RestoreCustom(s));
            restored.Text = ok ? "API própria anterior selecionada. Confira o vínculo da chave acima." : "Nenhuma configuração anterior guardada neste PC.";
            restored.Visibility = Visibility.Visible;
            if (ok) { LoadExtraValues(); LoadProfiles(); }
        };
        var restorePanel = new StackPanel { Spacing = 4, Margin = new Thickness(16, 0, 16, 0) };
        restorePanel.Children.Add(restore); restorePanel.Children.Add(restored);
        _apiSettingsPage.Children.Add(restorePanel);
    }

    private void BuildClipboardPage()
    {
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock { Text = global::WinStatusBar.Services.Localization.T("Área de transferência"), Style = (Style)Root.Resources["PageTitle"] });
        header.Children.Add(Help(global::WinStatusBar.Services.Localization.T("Histórico ilimitado e persistente, emojis e atalhos do Windows, integrados à barra. Itens fixados nunca são apagados pelos limites.")));
        ClipPage.Children.Add(header);

        ClipPage.Children.Add(TopicTitle(Localization.T("Uso")));
        ClipPage.Children.Add(Group(
            Toggle(global::WinStatusBar.Services.Localization.T("Histórico e emojis"), global::WinStatusBar.Services.Localization.T("Desligado, nada é capturado e Win+V / Win+. voltam a abrir os painéis do Windows. O histórico salvo é mantido."),
                s => s.ClipboardEnabled, (s, v) => s.ClipboardEnabled = v),
            Toggle(global::WinStatusBar.Services.Localization.T("Colar ao escolher um item"), global::WinStatusBar.Services.Localization.T("Cola direto no aplicativo que estava em uso. Desligado, o item só vai para a área de transferência (cole com Ctrl+V)."),
                s => s.ClipboardAutoPaste, (s, v) => s.ClipboardAutoPaste = v),
            Toggle(global::WinStatusBar.Services.Localization.T("Win+V abre este histórico"), global::WinStatusBar.Services.Localization.T("Substitui o histórico do Windows por uma barra na parte inferior do monitor ativo."),
                s => s.ClipboardWinV, (s, v) => s.ClipboardWinV = v),
            Toggle("Win+. e Win+; abrem os emojis", global::WinStatusBar.Services.Localization.T("No lugar do painel de emojis do Windows, com nomes em português e tons de pele."),
                s => s.ClipboardEmojiKeys, (s, v) => s.ClipboardEmojiKeys = v)));

        ClipPage.Children.Add(TopicTitle(Localization.T("Privacidade")));
        var autoNames = new ToggleSwitch
        {
            IsOn = ClipHost.AutoNames, OnContent = Localization.T("Ativado"), OffContent = Localization.T("Desativado"),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        autoNames.Toggled += (_, _) =>
        {
            try { ClipHost.SetAutoNames(autoNames.IsOn); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                autoNames.IsOn = ClipHost.AutoNames;
                App.Log("Não foi possível salvar a preferência de nomes automáticos.");
            }
        };
        ClipPage.Children.Add(Group(
            Row(Localization.T("Nomear novas cópias com IA neste PC"),
                Localization.T("Um modelo leve do Escolha por mim pode receber o app de origem e até 160 caracteres filtrados, o domínio ou o nome do arquivo. Imagens e arquivos ficam no PC. A filtragem não detecta todo dado sensível. Pode consumir cota ou créditos da API."), autoNames),
            Toggle(global::WinStatusBar.Services.Localization.T("Pausar captura"), global::WinStatusBar.Services.Localization.T("Enquanto pausado, nada do que você copiar entra no histórico."), s => s.ClipboardPaused, (s, v) => s.ClipboardPaused = v),
            Text(global::WinStatusBar.Services.Localization.T("Aplicativos ignorados"), global::WinStatusBar.Services.Localization.T("Nomes dos processos, separados por vírgula. Nada copiado neles entra no histórico. Conteúdo marcado como sensível pelo próprio app já é ignorado sempre."),
                "ex.: KeePass, Bitwarden", s => s.ClipboardIgnoredApps, (s, v) => s.ClipboardIgnoredApps = v)));

        ClipPage.Children.Add(TopicTitle(Localization.T("O que guardar")));
        ClipPage.Children.Add(Group(
            Toggle(global::WinStatusBar.Services.Localization.T("Imagens"), global::WinStatusBar.Services.Localization.T("Capturas de tela e imagens copiadas."), s => s.ClipboardCaptureImages, (s, v) => s.ClipboardCaptureImages = v),
            Choice(global::WinStatusBar.Services.Localization.T("Tamanho máximo de uma imagem"), global::WinStatusBar.Services.Localization.T("Imagens maiores não entram no histórico."),
                [(global::WinStatusBar.Services.Localization.T("Sem limite"), 0), ("5 MB", 5), ("10 MB", 10), ("20 MB", 20), ("50 MB", 50)], s => s.ClipboardMaxImageMb, (s, v) => s.ClipboardMaxImageMb = v),
            Toggle(global::WinStatusBar.Services.Localization.T("Arquivos e pastas"), global::WinStatusBar.Services.Localization.T("Itens copiados no Explorador de Arquivos (o histórico guarda o caminho)."), s => s.ClipboardCaptureFiles, (s, v) => s.ClipboardCaptureFiles = v),
            Choice(global::WinStatusBar.Services.Localization.T("Cópia de segurança dos arquivos"), global::WinStatusBar.Services.Localization.T("Guarda uma cópia para você colar mesmo se o original for movido ou apagado."),
                [(global::WinStatusBar.Services.Localization.T("Desligada"), 0), (global::WinStatusBar.Services.Localization.T("Até 10 MB"), 10), (global::WinStatusBar.Services.Localization.T("Até 25 MB"), 25), (global::WinStatusBar.Services.Localization.T("Até 100 MB"), 100), (global::WinStatusBar.Services.Localization.T("Até 500 MB"), 500)], s => s.ClipboardBackupLimitMb, (s, v) => s.ClipboardBackupLimitMb = v)));

        ClipPage.Children.Add(TopicTitle(Localization.T("Limites do histórico"), Localization.T("Limites")));
        _clipStats = Help(string.Empty);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(_clipStats, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        void UsageChanged()
        {
            if (!_closingForExit && _visiblePage == "clip" && AppWindow.IsVisible) UpdateClipStats();
        }
        ClipHost.UsageChanged += UsageChanged;
        Closed += (_, _) => ClipHost.UsageChanged -= UsageChanged;
        var open = new HyperlinkButton { Content = global::WinStatusBar.Services.Localization.T("Abrir pasta do histórico"), Padding = new Thickness(0) };
        open.Click += (_, _) => ClipHost.OpenDataFolder();
        var clear = new Button { Content = global::WinStatusBar.Services.Localization.T("Limpar histórico…") };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        actions.Children.Add(clear); actions.Children.Add(open);
        var summary = new StackPanel { Padding = new Thickness(16, 12, 16, 12), Spacing = 10 };
        summary.Children.Add(_clipStats); summary.Children.Add(actions);
        clear.Click += (_, _) => ConfirmClear(summary, clear);
        ClipPage.Children.Add(Group(
            Choice(global::WinStatusBar.Services.Localization.T("Quantidade máxima de itens"), global::WinStatusBar.Services.Localization.T("Ao passar do limite, sai o item usado há mais tempo."),
                [(global::WinStatusBar.Services.Localization.T("Ilimitada"), 0), ("100", 100), ("250", 250), ("500", 500), ("1.000", 1000), ("5.000", 5000)], s => s.ClipboardMaxItems, (s, v) => s.ClipboardMaxItems = v),
            Choice(global::WinStatusBar.Services.Localization.T("Apagar itens sem uso há mais de"), global::WinStatusBar.Services.Localization.T("Conta a partir da última vez que o item foi copiado ou colado."),
                [(global::WinStatusBar.Services.Localization.T("Nunca"), 0), (global::WinStatusBar.Services.Localization.T("1 dia"), 1), (global::WinStatusBar.Services.Localization.T("7 dias"), 7), (global::WinStatusBar.Services.Localization.T("30 dias"), 30), (global::WinStatusBar.Services.Localization.T("90 dias"), 90), ("1 ano", 365)], s => s.ClipboardMaxAgeDays, (s, v) => s.ClipboardMaxAgeDays = v),
            Choice(global::WinStatusBar.Services.Localization.T("Limite de mídia não fixada"), global::WinStatusBar.Services.Localization.T("Imagens e cópias de arquivos não fixados. Ao passar do limite, saem as mais antigas."),
                [(global::WinStatusBar.Services.Localization.T("Ilimitado"), 0), ("100 MB", 100), ("250 MB", 250), ("500 MB", 500), ("1 GB", 1024), ("5 GB", 5120)], s => s.ClipboardMaxStorageMb, (s, v) => s.ClipboardMaxStorageMb = v),
            summary));
    }

    /// <summary>Confirmação dentro da própria página antes de apagar (fixados são mantidos).</summary>
    private void ConfirmClear(StackPanel host, Button clear)
    {
        if (!S.ClipboardEnabled || ClipHost.Stats() is null) { UpdateClipStats(); return; }
        var pending = ClipHost.PlanClear();
        int n = pending.Length;
        if (n <= 0) { _clipStats!.Text = global::WinStatusBar.Services.Localization.T("Não há itens não fixados para apagar."); return; }
        var bar = new InfoBar
        {
            IsOpen = true, Severity = InfoBarSeverity.Warning, IsClosable = false,
            Title = $"Apagar {n:N0} itens?", Message = global::WinStatusBar.Services.Localization.T("Os itens fixados serão mantidos. Esta ação não pode ser desfeita."),
        };
        var yes = new Button { Content = global::WinStatusBar.Services.Localization.T("Apagar") };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var st)) yes.Style = (Style)st;
        var no = new Button { Content = global::WinStatusBar.Services.Localization.T("Cancelar") };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(yes); buttons.Children.Add(no);
        bar.ActionButton = null;
        bar.Content = buttons;
        clear.IsEnabled = false;
        host.Children.Add(bar);
        void Close() { host.Children.Remove(bar); clear.IsEnabled = true; UpdateClipStats(); }
        no.Click += (_, _) => Close();
        yes.Click += async (_, _) =>
        {
            yes.IsEnabled = no.IsEnabled = false;
            var result = await ClipHost.ClearUnpinnedAsync(pending);
            Close();
            string detail = result.Pending > 0 ? $"{result.Pending:N0} exclusões pendentes até reabrir. " : "";
            if (result.Failed > 0) detail += $"{result.Failed:N0} falhas ao excluir. ";
            _clipStats!.Text = $"{result.Removed:N0} itens apagados. " + detail + _clipStats.Text;
        };
    }

    private void UpdateClipStats()
    {
        if (_clipStats is null) return;
        if (!S.ClipboardEnabled) { _clipStats.Text = Localization.T("A área de transferência está desligada."); return; }
        if (ClipHost.StartFailed) { _clipStats.Text = Localization.T("Não foi possível iniciar o histórico."); return; }
        if (ClipHost.Stats() is not { } usage)
        {
            _clipStats.Text = ClipHost.RetryingHistory ? Localization.T("Falha na leitura. Aguardando nova tentativa.") : Localization.T("Carregando histórico…");
            return;
        }
        static string Size(long bytes) => bytes >= 1073741824 ? $"{bytes / 1073741824.0:0.0} GB"
            : bytes >= 1048576 ? $"{bytes / 1048576.0:0.0} MB" : bytes >= 1024 ? $"{bytes / 1024.0:0.0} KB" : $"{bytes} B";
        _clipStats.Text = (usage.Partial ? Localization.T("Leitura parcial") + " · " : "")
            + Localization.F("{0:N0} itens · {1:N0} fixados · estimativa dos itens {2}", usage.Count, usage.Pinned, Size(usage.Estimated))
            + "\n" + Localization.T("Mídia não fixada sujeita ao limite") + " · " + Size(usage.LimitedMedia)
            + (ClipHost.Paused ? " · " + Localization.T("Captura pausada") : string.Empty);
    }

    internal void ReloadAfterRestore()
    {
        _saveTimer?.Stop(); // um salvamento pendente da tela anterior não pode desfazer a restauração
        LoadValues();
        LoadExtraValues(afterRestore: true);
        _displayedRevision = _app.Settings.RestoreRevision;
        Root.RequestedTheme = App.IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
        UpdateCaptionTheme();
    }

    /// <summary>Recarrega os controles extras quando a janela é reaberta (os valores podem ter mudado pela bandeja).</summary>
    private void LoadExtraValues(bool afterRestore = false)
    {
        UpdateCloudWarning();
        _extrasLoading = true;
        try
        {
            if (afterRestore)
            {
                _reloadCommandHotkey?.Invoke();
                _reloadApiProfiles?.Invoke();
                foreach (var refresh in _restoreControls) refresh();
            }
            if (_historyFolderPath is not null) _historyFolderPath.Text = WinStatusBar.Services.ConversationStore.Folder;
            foreach (var (control, read) in _extras)
            {
                object value = read(S);
                switch (control)
                {
                    case ToggleSwitch t: t.IsOn = (bool)value; break;
                    case ComboBox c: SelectValue(c, (int)value); break;
                    case TextBox x: if (afterRestore || x.FocusState == FocusState.Unfocused) x.Text = (string)value; break;
                }
            }
            RefreshShortcutOrder();
        }
        finally { _extrasLoading = false; }
        UpdateClipStats();
    }

    // ------------------------------------------------------------------ peças (mesmo estilo das linhas em XAML)
    private readonly TextBlock _cloudBackupWarning = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

    private void UpdateCloudWarning()
    {
        string? issue = _app.Settings.CloudBackupIssue;
        _cloudBackupWarning.Text = issue is null ? "" : Localization.T(issue);
        _cloudBackupWarning.Visibility = issue is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Commit(Action<AppSettings> change)
    {
        if (_extrasLoading || _loading) return;
        try
        {
            if (!_app.Settings.TryChangeWindow(_displayedRevision, change)) return;
            UpdateCloudWarning();
            _app.ApplySettings();
            SaveStatusIcon.Glyph = "";
            SaveStatusText.Text = global::WinStatusBar.Services.Localization.F("Alterações salvas · {0:HH:mm}", new object?[] {DateTime.Now});
        }
        catch (Exception ex)
        {
            SaveStatusIcon.Glyph = "";
            SaveStatusText.Text = global::WinStatusBar.Services.Localization.T("Não foi possível salvar a alteração. Tente novamente.");
            App.Log(global::WinStatusBar.Services.Localization.T("Configurações (extras): ") + ex.Message);
        }
        UpdateClipStats();
    }

    private Grid Row(string title, string? help, FrameworkElement control)
    {
        var row = new Grid { Padding = new Thickness(16, 12, 16, 12), ColumnSpacing = 20, RowSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, Style = (Style)Root.Resources["SettingTitle"] });
        if (help is not null) text.Children.Add(Help(help));
        var host = new Grid { VerticalAlignment = VerticalAlignment.Center };
        if (control is Button) control.HorizontalAlignment = HorizontalAlignment.Right;
        host.Children.Add(control);
        Grid.SetColumn(host, 1);
        row.Children.Add(text); row.Children.Add(host);
        row.SizeChanged += OnSettingRowSizeChanged; // mesma adaptação a janelas estreitas das demais linhas
        return row;
    }

    private Grid Toggle(string title, string? help, Func<AppSettings, bool> get, Action<AppSettings, bool> set)
    {
        var t = new ToggleSwitch { OnContent = global::WinStatusBar.Services.Localization.T("Ativado"), OffContent = global::WinStatusBar.Services.Localization.T("Desativado"), HorizontalAlignment = HorizontalAlignment.Right, IsOn = get(S) };
        t.Toggled += (_, _) => Commit(s => set(s, t.IsOn));
        _extras.Add((t, s => get(s)));
        return Row(title, help, t);
    }

    private Grid Choice(string title, string? help, (string Label, int Value)[] options, Func<AppSettings, int> get, Action<AppSettings, int> set)
    {
        var box = new ComboBox { Style = (Style)Root.Resources["SettingChoice"] };
        foreach (var (label, value) in options) box.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        SelectValue(box, get(S));
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: int v }) Commit(s => set(s, v)); };
        _extras.Add((box, s => get(s)));
        return Row(title, help, box);
    }

    private Grid Text(string title, string? help, string placeholder, Func<AppSettings, string> get, Action<AppSettings, string> set)
    {
        var box = new TextBox { PlaceholderText = placeholder, Text = get(S), TextWrapping = TextWrapping.Wrap };
        box.LostFocus += (_, _) => { if (box.Text != get(S)) Commit(s => set(s, box.Text.Trim())); };
        _extras.Add((box, s => get(s)));
        return Row(title, help, box);
    }

    /// <summary>Seleciona a opção do valor salvo; um valor fora da lista ganha uma opção própria.</summary>
    private static void SelectValue(ComboBox box, int value)
    {
        var item = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == value);
        if (item is null) { item = new ComboBoxItem { Content = value.ToString("N0"), Tag = value }; box.Items.Add(item); }
        box.SelectedItem = item;
    }

    private Border Group(params FrameworkElement[] rows)
    {
        var stack = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0 && rows[i] is not TextBlock) stack.Children.Add(new Border { Height = 1, Background = WinStatusBar.Services.ThemeBrushes.Get("DividerStrokeColorDefaultBrush") });
            // Texto de ajuda solto no cartão: mesmo recuo das linhas (16), para alinhar com os títulos e as descrições.
            if (rows[i] is TextBlock loose && loose.Margin == default) loose.Margin = new Thickness(16, 0, 16, 12);
            stack.Children.Add(rows[i]);
        }
        return new Border { Style = (Style)Root.Resources["SettingsGroup"], Child = stack };
    }

    private TextBlock GroupTitle(string text) => new() { Text = text, Style = (Style)Root.Resources["GroupTitle"] };
    private TextBlock Help(string text) => new() { Text = text, Style = (Style)Root.Resources["SettingHelp"] };
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using WinStatusBar.Views.Panels;
using WinStatusBar.Services;
namespace WinStatusBar.Views;

/// <summary>Official pages rendered unchanged. Authentication belongs to the site;
/// only numeric usage/billing responses already requested by the page are observed. No credentials are read.</summary>
internal sealed class OpenAiDashboardView : Grid
{
    private const string Usage = "https://platform.openai.com/usage";
    private const string Billing = "https://platform.openai.com/settings/organization/billing/overview";
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinStatusBar", "OpenAiDashboard");
    private static readonly string EnabledFile = Path.Combine(Folder, "enabled");
    private static Task<CoreWebView2Environment>? _environment;
    private static Window? _window;
    private static OpenAiDashboardView? _windowView;
    private static Windows.Graphics.RectInt32 _visibleBounds = new(100, 100, 1100, 800);
    private static bool _interactive;
    private DashboardReading? _reading;
    private readonly WebView2 _web = new() { MinHeight = 300 };
    private readonly TextBlock _status = PanelKit.Caption("Painel oficial · platform.openai.com", 11);
    private bool _initialized, _closed;
    private string _page = Billing;
    public OpenAiDashboardView(bool expanded = false)
    {
        RowSpacing = 6;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void Add(string label, Action action) { var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(8, 4, 8, 4) }; b.Click += (_, _) => action(); toolbar.Children.Add(b); }
        Add("Uso", () => Navigate(Usage));
        Add("Saldo", () => BeginSync(Billing));
        Add("↻", () => BeginSync(_page));
        if (!expanded) Add("Entrar / ampliar ↗", () => ShowWindow(_page));
        Children.Add(toolbar);
        Grid.SetRow(_status, 1); Children.Add(_status);
        Grid.SetRow(_web, 2); Children.Add(_web);
        if (!expanded) _web.Height = 420;
        Loaded += async (_, _) => await InitializeAsync();
        Unloaded += (_, _) => { _closed = true; _web.Close(); };
    }
    private static async Task<CoreWebView2Environment> EnvironmentAsync()
    {
        Directory.CreateDirectory(Folder);
        return await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(Folder, "Profile"), null);
    }
    private async Task InitializeAsync()
    {
        if (_initialized || _closed) return;
        _initialized = true;
        try
        {
            _environment ??= EnvironmentAsync();
            var environment = await _environment;
            if (_closed) return;
            await _web.EnsureCoreWebView2Async(environment);
            if (_closed) return;
            _web.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false;
            _web.CoreWebView2.WebResourceResponseReceived += async (_, e) =>
            {
                try
                {
                    var uri = new Uri(e.Request.Uri);
                    if (_closed || _reading is not { } reading || e.Request.Method != "GET" ||
                        !DashboardReading.Accepts(uri) || e.Response.StatusCode != 200) return;
                    using var content = await e.Response.GetContentAsync();
                    using var reader = new StreamReader(content.AsStreamForRead());
                    string json = await reader.ReadToEndAsync();
                    if (_closed || reading != _reading) return; // saiu da conta, pausou ou iniciou outra leitura
                    string? Id(string header) => e.Response.Headers.Contains(header) ? e.Response.Headers.GetHeader(header) : null;
                    if (reading.Observe(uri, json, Id("openai-organization"), Id("openai-project")) is not { } result) return;
                    OpenAiDashboardSession.Publish(result, reading.Complete);
                    if (reading.Complete)
                    {
                        _status.Text = "Saldo e gráficos sincronizados com o menu.";
                        _reading = null;
                        CloseBackgroundWindow();
                    }
                    else
                    {
                        _status.Text = $"Saldo disponível · US$ {result.Balance:N2}";
                        // Deixe o faturamento aberto para quem entrou. Só a janela de fundo busca os gráficos sozinha.
                        if (!_interactive && _page == Billing)
                        {
                            await Task.Delay(500);
                            if (!_closed && !_interactive && reading == _reading && _page == Billing) Navigate(Usage);
                        }
                    }
                }
                catch (Exception ex) { App.Log("Métricas do painel OpenAI: " + ex.Message); }
            };

            _web.CoreWebView2.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != "https") { e.Cancel = true; return; }
                _status.Text = "Página oficial / login · " + uri.Host;
            };
            _web.CoreWebView2.NavigationCompleted += (_, e) =>
            {
#if DEBUG
                App.Log("Painel OpenAI: navegação " + (e.IsSuccess ? "concluída" : e.WebErrorStatus.ToString()));
#endif
                if (!e.IsSuccess) _status.Text = "Não foi possível carregar a página. Use Atualizar ou tente novamente mais tarde.";
            };
            _web.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme == "https") _web.CoreWebView2.Navigate(uri.AbsoluteUri);
            };
            if (_reading is not null) _web.CoreWebView2.Navigate(_page);
        }
        catch (Exception ex) { _environment = null; _status.Text = "Painel web indisponível: " + ex.Message; }
    }
    private void Navigate(string page) { _page = page; _web.CoreWebView2?.Navigate(page); }
    public static bool Enabled => File.Exists(EnabledFile);
    public static void Refresh()
    {
        if (!Enabled || _interactive || _windowView?._reading is not null) return;
        ShowWindow(Billing, true);
    }
    internal static void ShowWindow(string page = Billing, bool background = false)
    {
        if (_window is not null)
        {
            if (!background)
            {
                _interactive = true;
                _window.AppWindow.MoveAndResize(_visibleBounds);
                _window.AppWindow.IsShownInSwitchers = true;
                _window.Activate();
            }
            _windowView?.BeginSync(page); return;
        }
        var view = new OpenAiDashboardView(true) { _page = page, Padding = new Thickness(12) };
        _windowView = view;
        var window = _window = new Window { Title = "OpenAI · uso e saldo da API", Content = view, SystemBackdrop = new MicaBackdrop() };
        var monitor = WinStatusBar.Interop.Win32.GetMonitors().FirstOrDefault(m => m.IsPrimary);
        if (monitor is not null)
        {
            int width = Math.Min((int)(1100 * monitor.Dpi / 96.0), monitor.Work.Width - 32);
            int height = Math.Min((int)(800 * monitor.Dpi / 96.0), monitor.Work.Height - 32);
            _visibleBounds = new Windows.Graphics.RectInt32(monitor.Work.Left + (monitor.Work.Width - width) / 2, monitor.Work.Top + (monitor.Work.Height - height) / 2, width, height);
        }
        _interactive = !background;
        window.AppWindow.IsShownInSwitchers = !background;
        // WebView2 needs a loaded XAML host. Place it outside every monitor BEFORE
        // showing it, without activation or a taskbar entry; Activate-then-Hide flashes.
        var bounds = _visibleBounds;
        if (background)
        {
            bounds.X = WinStatusBar.Interop.Win32.GetMonitors().Select(m => m.Work.Left).DefaultIfEmpty(0).Min() - bounds.Width - 1024;
            bounds.Y = WinStatusBar.Interop.Win32.GetMonitors().Select(m => m.Work.Top).DefaultIfEmpty(0).Min() - bounds.Height - 1024;
        }
        window.AppWindow.MoveAndResize(bounds);
        if (File.Exists(App.IconPath)) window.AppWindow.SetIcon(App.IconPath);
        // Fechar a janela fecha de verdade (antes só escondia e o navegador dela ficava aberto); a posição é lembrada.
        window.AppWindow.Closing += (_, _) =>
        {
            if (_interactive) _visibleBounds = new(window.AppWindow.Position.X, window.AppWindow.Position.Y, window.AppWindow.Size.Width, window.AppWindow.Size.Height);
            _interactive = false;
        };
        window.Closed += (_, _) =>
        {
            view._closed = true; view._web.Close(); _window = null; _windowView = null;
            // Após o login, complete os gráficos em segundo plano, sem tirar a página de saldo da tela.
            if (view._reading is { HasCredit: true } && Enabled) window.DispatcherQueue.TryEnqueue(Refresh);
        };
        view.BeginSync(page);
        if (background) window.AppWindow.Show(false);
        else window.Activate();
    }
    private async void BeginSync(string page)
    {
        var reading = _reading = new DashboardReading();
        Navigate(page);
        if (_interactive) return; // O login pode levar mais de 45 segundos.
        await Task.Delay(TimeSpan.FromSeconds(45));
        if (!_closed && reading == _reading)
        {
            _reading = null;
            CloseBackgroundWindow();
        }
    }

    /// <summary>
    /// Sincronização em segundo plano terminada (ou sem login): fecha a janela em vez de só escondê-la. O navegador do
    /// WebView2 dela ocupava centenas de MB o tempo todo; a próxima sincronização abre outra, com o mesmo login (os
    /// cookies ficam gravados no perfil). Fora do evento da página, pela fila da interface.
    /// </summary>
    private void CloseBackgroundWindow()
    {
        if (_interactive || _closed || !ReferenceEquals(_windowView, this) || _window is not { } window) return;
        window.DispatcherQueue.TryEnqueue(() => { if (!_interactive && ReferenceEquals(_windowView, this)) window.Close(); });
    }
    public static void Pause()
    {
        Suspend();
        if (!_interactive) _window?.Close();
    }
    private static void Suspend()
    {
        if (File.Exists(EnabledFile)) File.Delete(EnabledFile);
        if (_windowView is { } view) { view._reading = null; view._web.CoreWebView2?.Stop(); }
    }
    public static FrameworkElement Section()
    {
        var root = new StackPanel { Spacing = 8 };
        var state = PanelKit.Caption("", 12);
        var connect = PanelKit.Small(new Button { Style = (Style)Application.Current.Resources["AccentButtonStyle"] });
        void RefreshState()
        {
            var data = OpenAiDashboardSession.Display;
            connect.Content = Enabled && data?.Balance is not null ? "Ver saldo" : "Entrar na OpenAI";
            state.Text = data is null
                ? "Para ver o saldo, entre na OpenAI com acesso ao faturamento da organização. Não é preciso configurar outra chave."
                : (Enabled ? "" : "Sincronização pausada · ") + (data.Account is { Length: > 0 } org ? org + " · " : "")
                    + $"Saldo atualizado em {data.Updated.LocalDateTime:dd/MM HH:mm}";
        }
        RefreshState(); root.Children.Add(state);
        connect.Click += (_, _) =>
        {
            Directory.CreateDirectory(Folder); File.WriteAllText(EnabledFile, "1");
            RefreshState();
            ShowWindow(Billing);
        };
        var refresh = WinStatusBar.Views.Panels.PanelKit.Small(new Button { Content = "Sincronizar", FontSize = 12 });
        refresh.Click += (_, _) => { if (Enabled && !_interactive) Refresh(); else ShowWindow(Billing); };
        var logout = new Button { Content = "Sair…", FontSize = 12 };
        ToolTipService.SetToolTip(logout, "Sair do painel de faturamento");
        logout.Click += async (_, _) =>
        {
            // Confirmação no lugar da linha de botões (uma janela de diálogo do menu ficaria invisível e travaria os cliques).
            if (logout.Parent is not FrameworkElement row) return;
            if (!await InlinePrompt.AskAsync(row, "Sair da conta de faturamento?",
                    "Remove a sessão do painel OpenAI desta barra e os dados de faturamento em cache. As chaves de API de conversa, a chave administrativa e o login do Codex são conexões separadas.",
                    "Sair deste painel")) return;
            logout.IsEnabled = false;
            try
            {
                Suspend();
                if (_windowView is null) ShowWindow(background: true);
                var view = _windowView ?? throw new InvalidOperationException();
                view._reading = null;
                _environment ??= EnvironmentAsync();
                await view._web.EnsureCoreWebView2Async(await _environment);
                view._web.CoreWebView2.Stop();
                await view._web.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
                OpenAiDashboardSession.Clear();
                RefreshState();
                state.Text += "\nSessão local do painel encerrada. Chaves de API mantidas; remova-as nos controles específicos se desejar.";
            }
            catch { state.Text = "Não foi possível confirmar a saída do painel. Abra o faturamento e saia pelo site."; }
            finally
            {
                if (_windowView?._reading is null) _window?.Close();
                logout.IsEnabled = true;
            }
        };
        // Ações lado a lado, como antes (07/11/2026); quem chama pode inserir mais botões nesta linha (Tag "actions").
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Tag = "actions" };
        actions.Children.Add(connect); actions.Children.Add(refresh); actions.Children.Add(logout);
        root.Children.Add(actions);
        root.Loaded += (_, _) => { RefreshState(); OpenAiDashboardSession.Changed += RefreshState; };
        root.Unloaded += (_, _) => OpenAiDashboardSession.Changed -= RefreshState;
        return root;
    }
}

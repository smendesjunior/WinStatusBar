using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using WinStatusBar.Core.Ai;
using static WinStatusBar.Core.Ai.DeepSeekChatBridge;

namespace WinStatusBar.Services;

/// <summary>Perfil exclusivo para o site oficial. Somente a pessoa interage com a página de login.</summary>
internal static class DeepSeekWebSession
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinStatusBar", "DeepSeekWeb");
    private static readonly string Marker = Path.Combine(Folder, "connected");
    private static readonly IdleCloser Idle = new(IdleCloser.Configured, ReleaseAsync);
    private static DispatcherQueue? _ui;
    private static Window? _window;
    private static WebView2? _web;
    private static bool _interactive, _busy;
    private static string? _session, _chatUrl;
    private static volatile bool _signedIn = File.Exists(Marker);
    public static bool SignedIn => _signedIn;

    public static void Install(DispatcherQueue ui)
    {
        _ui = ui;
        Connected = () => SignedIn;
        Runner = (prompt, options, progress, ct) => OnUi(() => AskAsync(prompt, options, progress, ct));
    }

    private static void Mark(bool connected)
    {
        _signedIn = connected;
        try
        {
            if (connected) File.WriteAllText(Marker, "1");
            else File.Delete(Marker);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static Task<T> OnUi<T>(Func<Task<T>> action)
    {
        if (_ui?.HasThreadAccess == true) return action();
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_ui?.TryEnqueue(async () =>
        {
            try { result.TrySetResult(await action()); }
            catch (OperationCanceledException) { result.TrySetCanceled(); }
            catch (Exception ex) { result.TrySetException(ex); }
        }) != true) result.TrySetException(new InvalidOperationException("Interface indisponível."));
        return result.Task;
    }

    private static async Task<CoreWebView2> OpenAsync(bool login)
    {
        if (_web?.CoreWebView2 is { } existing) return existing;
        var web = _web = new WebView2();
        var window = _window = new Window { Title = "DeepSeek Chat · chat.deepseek.com · WinStatusBar", Content = web };
        _interactive = login;
        if (login)
        {
            window.AppWindow.Closing += (sender, e) =>
            {
                if (!_interactive) return;
                e.Cancel = true;
                window.AppWindow.Hide();
                _ = FinishLoginAsync();
            };
            window.Activate();
        }
        else
        {
            window.AppWindow.IsShownInSwitchers = false;
            WebChatWindow.Prepare(window);
            window.AppWindow.Show(false);
        }
        Directory.CreateDirectory(Folder);
        var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(Folder, "Profile"),
            new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = HiddenWebPage.BrowserArguments });
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.NewWindowRequested += (sender, e) =>
        {
            // Deixe o WebView2 criar a janela nativa para preservar window.opener e o retorno do login.
            // Redirecionar a janela principal interrompe a página que aguarda a autenticação.
            e.Handled = !AllowLoginPopup(login && _interactive && _web == web, sender.Source, e.Uri);
        };
        return core;
    }

    public static async void ShowSignIn()
    {
        if (_interactive) { _window?.Activate(); return; }
        if (_busy) return;
        Close();
        try { (await OpenAsync(true)).Navigate(Home); }
        catch (Exception ex) { App.Log("DeepSeek Chat: " + ex.GetType().Name); Close(); }
    }

    private const string Input = """[...document.querySelectorAll('textarea')].find(e=>e.getClientRects().length && !e.disabled && !e.readOnly)""";
    private static async Task<bool> ReadyAsync(CoreWebView2 core) =>
        core.Source.StartsWith(Home, StringComparison.OrdinalIgnoreCase) &&
        await core.ExecuteScriptAsync("location.origin==='https://chat.deepseek.com' && !!(" + Input + ")") == "true";

    private static async Task FinishLoginAsync()
    {
        try { Mark(_web?.CoreWebView2 is { } core && await ReadyAsync(core)); }
        catch { Mark(false); }
        finally { Close(); }
    }

    private static void Close()
    {
        _interactive = false;
        _session = _chatUrl = null;
        _web?.Close(); _web = null;
        _window?.Close(); _window = null;
    }

    public static Task<bool> ReleaseAsync() => OnUi(() =>
    {
        if (_busy || _interactive) return Task.FromResult(false);
        Close();
        return Task.FromResult(true);
    });

    public static async Task<bool> SignOutAsync()
    {
        if (_busy || _interactive) return false;
        _busy = true;
        try
        {
            var core = await OpenAsync(false);
            await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
            Mark(false);
            return true;
        }
        catch { return false; }
        finally { Close(); _busy = false; }
    }

    // Não leia o texto global da página. Mensagens anteriores, rascunhos e raciocínio não são pedidos de ação.
    private const string ReadReply = """
        (() => {
          if (location.origin !== 'https://chat.deepseek.com') return null;
          const messages = [...document.querySelectorAll('.ds-message, [data-message-author-role]')];
          const last = messages.at(-1);
          const md = last?.querySelectorAll('.ds-markdown, [class*="markdown-body"]');
          const answer = md?.length ? md[md.length-1] : null;
          const text = answer?.innerText?.trim() || '';
          const stop = !!document.querySelector('[aria-label*="stop" i], [aria-label*="parar" i], [data-testid*="stop" i], .ds-typing-indicator');
          const code = answer?.querySelectorAll('pre');
          const block = code?.length===1 && answer.children.length===1 ? code[0].innerText.trim() : '';
          return { count:messages.length, text:block.startsWith('WSB_DESKTOP') ? block : text, stop };
        })()
        """;

    private static async Task<JsonElement> ReadAsync(CoreWebView2 core) =>
        JsonSerializer.Deserialize<JsonElement>(await core.ExecuteScriptAsync(ReadReply));

    private static async Task<AgentPrompt.Result> AskAsync(string prompt, AgentPrompt.Options options, Action<string> progress, CancellationToken ct)
    {
        AgentPrompt.Result Error(string message) => new("", null, message);
        if (_busy) return Error("O DeepSeek Chat está respondendo outra pergunta.");
        if (!SignedIn || _interactive) return Error(LoginMessage);
        _busy = true;
        bool complete = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            var core = await OpenAsync(false);
            bool same = _session is not null && options.ResumeSession == _session && _chatUrl == core.Source && await ReadyAsync(core);
            if (!same)
            {
                _session = null;
                var navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void Loaded(CoreWebView2 _, CoreWebView2NavigationCompletedEventArgs e) => navigation.TrySetResult(e.IsSuccess);
                core.NavigationCompleted += Loaded;
                try
                {
                    core.Navigate(Home);
                    if (!await navigation.Task.WaitAsync(TimeSpan.FromSeconds(30), ct)) return Error("Não foi possível carregar o DeepSeek Chat.");
                }
                finally { core.NavigationCompleted -= Loaded; }
                for (int i = 0; i < 60 && !await ReadyAsync(core); i++) await Task.Delay(300, ct);
                if (!await ReadyAsync(core)) { Mark(false); return Error(LoginMessage); }
                _session = "deepseek-chat:" + Guid.NewGuid().ToString("N");
            }
            var paths = options.Attachments.Where(p => !new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif" }
                .Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)).ToArray();
            if (paths.Length > 0) prompt += "\n[Caminhos locais, sem envio do conteúdo]\n" + string.Join("\n", paths);
            string request = ConversationHandoff.WebRequest(prompt, same, options.History);
            if (request.Length > 16000) return Error("Texto longo demais para o DeepSeek Chat. Reduza os anexos ou inicie uma conversa.");
            int before = (await ReadAsync(core)).GetProperty("count").GetInt32();
            ct.ThrowIfCancellationRequested();
            string fill = "(() => { if(location.origin!=='https://chat.deepseek.com')return false; const i=" + Input +
                "; const text=" + JsonSerializer.Serialize(request.Replace("\r\n", "\n")) + """
                ; if(!i || i.value.trim())return false;
                i.focus(); Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype,'value').set.call(i,text);
                i.dispatchEvent(new Event('input',{bubbles:true}));
                return i.value===text && document.activeElement===i; })()
                """;
            if (await core.ExecuteScriptAsync(fill) != "true") return Error("Campo do DeepSeek indisponível ou com rascunho. Nada foi enviado.");
            await Task.Delay(180, ct);
            if (!await ReadyAsync(core)) return Error(LoginMessage);
            foreach (string type in new[] { "rawKeyDown", "keyUp" })
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new
                    { type, key = "Enter", code = "Enter", windowsVirtualKeyCode = 13, modifiers = 0 }));
            string previous = "";
            int stable = 0;
            for (int n = 0; n < 480; n++)
            {
                await Task.Delay(500, ct);
                var reply = await ReadAsync(core);
                if (reply.ValueKind != JsonValueKind.Object) return Error(LoginMessage);
                int count = reply.GetProperty("count").GetInt32();
                if (n >= 30 && count == before) return Error("O site não confirmou o envio ao DeepSeek. Verifique a sessão. Não repeti o envio.");
                if (count < before + 2) continue;
                string text = reply.GetProperty("text").GetString() ?? "";
                if (text.Length == 0) continue;
                if (text != previous) { previous = text; stable = 0; progress(text); }
                else if (reply.GetProperty("stop").GetBoolean()) stable = 0;
                else if (++stable >= 5)
                {
                    complete = true; _chatUrl = core.Source;
                    return new(text, _session, null);
                }
            }
            return Error("O DeepSeek Chat não concluiu a resposta a tempo. Nenhuma resposta parcial foi executada.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { App.Log("DeepSeek Chat: " + ex.GetType().Name); return Error("Não consegui confirmar a resposta do site do DeepSeek. Verifique a conexão e o login."); }
        finally
        {
            _busy = false;
            if (!complete) Close();
            else Idle.Restart(_ui);
        }
    }
}

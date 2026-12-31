using Microsoft.UI.Xaml;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.QuickActions;
using WinStatusBar.Services;
using T = WinStatusBar.Core.Ai.AgentPrompt.Target;

namespace WinStatusBar.Views;

public sealed partial class BarWindow
{
    private string[] ManualFiles() => _attachments.Where(a => a != _activeFile && a != _contextTextFile).ToArray();

    // A captura ocorre ao abrir Ações. Não mantém objetos do Office, texto ou listas do Explorer entre aberturas.
    private async Task<QuickTarget> CaptureActionsAsync()
    {
        var manual = ManualFiles();
        if (!_useContext) return new(0, 0, "", "", manual);
        ActiveDocumentContext.Rect? screen = CurrentMonitor() is { } m
            ? new() { Left = m.Bounds.Left, Top = m.Bounds.Top, Right = m.Bounds.Right, Bottom = m.Bounds.Bottom } : null;
        var scope = ActiveDocumentContext.ActionWindow(screen, manual);
        if (scope.App.Length == 0) return scope;
        // Nunca tratar a captura da tela ou a extração automática de texto como imagem/documento do usuário.
        if (manual.Length == 0 && scope.Window == _activeWindow && scope.App is not ("explorer" or "excel" or "winword" or "powerpnt" or "acad")
            && _activeFile is { } file && !file.StartsWith(ContextCache.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && Path.GetExtension(file).ToLowerInvariant() is ".pdf" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".tiff" or ".bmp")
            scope = scope with { Files = [file] };
        try
        {
            return await ActionSta.Run(() => ActionCatalog.Capture(scope), CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex)
        {
            App.Log("Ações: seleção indisponível · " + ex.GetType().Name);
            return scope with { Selection = "Seleção indisponível" };
        }
    }

    private static void VerifyWindow(QuickTarget t)
    {
        var now = ActiveDocumentContext.ActionWindow(null, [], t.Window);
        if (now.Window != t.Window || now.Pid != t.Pid || now.App != t.App || now.Title != t.Title)
            throw new InvalidOperationException("A janela mudou. Abra Ações novamente.");
    }

    private static string? ReadActionPage(QuickTarget t)
    {
        VerifyWindow(t);
        string? page = ScreenText.FromBrowser(t.Window, t.App)?.Body;
        VerifyWindow(t);
        return page;
    }

    private static async Task RecheckAsync(QuickTarget t, QuickAction action, CancellationToken ct)
    {
        bool explorer = t.Identity.StartsWith("explorer:", StringComparison.Ordinal);
        if (t.Window != 0 && (explorer || !ActionCatalog.FilesOnly(action)))
        {
            VerifyWindow(t);
            if (t.Identity.Length > 0)
            {
                var clean = ActiveDocumentContext.ActionWindow(null, explorer ? [] : t.Files, t.Window);
                var fresh = await ActionSta.Run(() => ActionCatalog.Capture(clean), ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
                if (!ActionCatalog.SameSelection(t, fresh))
                    throw new InvalidOperationException("A seleção mudou. Abra Ações novamente.");
            }
        }
        if ((ActionCatalog.FilesOnly(action) || action.Group is "PowerPoint" or ActionCatalog.Personal)
            && t.Files.Any(f => !Path.Exists(f))) throw new InvalidOperationException("Um arquivo não está mais disponível. Confira a seleção.");
    }

    private string? ActionBlocked(QuickAction action)
    {
        if (action.Disabled != null) return action.Disabled;
        if (IsChatDestination && (action.UsesAI || action.Agent != null))
            return "Selecione “Escolha por mim” ou uma IA que responda no painel.";
        if (action.Agent != null && !_settings.Current.ContextActionsEnabled)
            return "Ative o controle do computador nas configurações para usar esta ação.";
        if ((action.Writes || action.Agent != null) && (!_allowEdits || IsChatDestination))
            return "Ative Editar no painel para executar esta ação.";
        return null;
    }

    // Usa o mesmo seletor automático do chat. Só o nome da tarefa vai ao roteador.
    // A IA de transformação recebe apenas a entrada preparada pela função, sem ferramentas de edição.
    private async Task<TurnAgent> ActionModelAsync(QuickTarget target, QuickAction action, CancellationToken ct)
    {
        if (DestinationKey() == "auto")
        {
            if (_conv is { AutoReason: not null } conv)
            {
                if (RouteBlocked(conv.Target)) throw new InvalidOperationException(RouteBlockedNote(conv.Target));
                return new(conv.Target, conv.Model, conv.Effort);
            }
            bool desktop = action.Agent != null;
            string request = action.Group + " · " + action.Name + (desktop ? " · usar ferramentas do computador" : " · transformar texto e retornar dados estruturados");
            var route = await ChooseDestinationAsync(request, ct, new(desktop ? target.Files.Length : 0, desktop, false));
            if (!route.CanRun) throw new InvalidOperationException("Nenhuma IA disponível. Confira as contas e modelos.");
            return new(route.Target, route.Model, route.Effort);
        }
        T t = CurrentTarget();
        var selected = Preferred(t);
        var catalog = await CatalogFor(t, ct: ct);
        var (model, effort) = Effective(t, catalog, selected);
        return new(t, model, effort);
    }

    private async Task ExecuteActionAsync(QuickAction action, QuickTarget target, string input)
    {
        if (_running || _submitting != null || _closing) return;
        if (ActionBlocked(action) is { } reason) { SetNote(reason); return; }
        _commandCts?.Cancel();
        var cts = _commandCts = _edits.StartCommand(action.Writes || action.Agent != null);
        var profile = CurrentProfile();
        _commandProfile = profile;
        _commandDestination = DestinationKey();
        _commandDesktop = action.Agent != null;
        var ct = cts.Token;
        _running = true;
        _interrupted = false;
        _contextRequest++;
        _commandGlow?.SetActive(true);
        UpdateSendIcon();
        string label = action.Name;
        string origin = ActionCatalog.FilesOnly(action) ? ActionCatalog.FileLabel(target)
            : string.Join(" · ", new[] { ActionCatalog.AppName(target), target.Selection }.Where(x => x.Length > 0));
        bool ai = action.UsesAI || action.Agent != null;
        var answer = _currentAnswer = AddAssistantBlock(label);
        _chatScroll!.Visibility = Visibility.Visible;
        _chatFollow = true;
        answer.StartProgress(origin, action.Name, false, false, _ => { });
        answer.SetPhase(ai && DestinationKey() == "auto" ? "Escolhendo a IA" : label);
        FollowChatEnd();
        // A ação só entra na pílula quando consulta a IA, uma vez mesmo com vários trechos.
        string activityId = "action-" + Guid.NewGuid().ToString("N");
        string? activityRun = null;
        Exception? failure = null;
        int receiving = 0;
        try
        {
            string dest = DestinationKey();
            TurnAgent? turn = ai ? await ActionModelAsync(target, action, ct) : null;
            ct.ThrowIfCancellationRequested();
            if (ActionBlocked(action) is { } block) throw new InvalidOperationException(block);
            if (_commandCts != cts || _closing) return;
            if (turn != null && (dest != DestinationKey() || profile != CurrentProfile())) throw new InvalidOperationException("A IA mudou. Escolha a ação novamente.");
            if (dest == "auto" && turn is { } route && RouteBlocked(route.Target)) throw new InvalidOperationException(RouteBlockedNote(route.Target));
            var api = turn?.Target == T.Api ? ApiConfig() : null;
            if (turn is { } plan)
            {
                label += " · " + TargetLabel(plan.Target, plan.Model, plan.Effort);
                if (plan.Target == T.Gemini) AdditionalAiAccounts.PrepareGemini(_settings.Current);
            }
            else label += " · Local";
            answer.SetPhase(action.Name);
            SetNote(label);
            using var desktop = new DesktopControlClient(() => !ct.IsCancellationRequested && _settings.Current.ContextActionsEnabled && _allowEdits,
                token => ConfirmDesktopElevationAsync(token));
            async Task<string> Call(string prompt, AgentPrompt.Options options, CancellationToken token)
            {
                if (turn is not { } agent) throw new InvalidOperationException("IA não configurada para esta ação.");
                ct.ThrowIfCancellationRequested();
                token.ThrowIfCancellationRequested();
                if (profile != CurrentProfile()) throw new OperationCanceledException(ct);
                if (dest == "auto" && RouteBlocked(agent.Target)) throw new InvalidOperationException("Destino com cota esgotada.");
                activityRun ??= BeginActivity(activityId, agent.Target, agent.Model, action: true);
                if (activityRun != null)
                    options = options with { OnAntigravityConversation = id => _hub.ApiActivity.AttachAntigravity(activityId, activityRun, id) };
                var reply = await AgentPrompt.RunAsync(agent.Target, prompt, agent.Model, agent.Effort, api, options, text =>
                {
                    if (activityRun != null) _hub.ApiActivity.ObserveResponse(activityId, activityRun, text);
                    if (activityRun != null && Interlocked.Exchange(ref receiving, 1) == 0)
                        _hub.ApiActivity.Receiving(activityId, activityRun);
                }, token);
                token.ThrowIfCancellationRequested();
                if (activityRun != null) _hub.ApiActivity.ObserveResponse(activityId, activityRun, reply.Text);
                if (AiErrorExplainer.IsInterrupted(reply.Error)) throw new OperationCanceledException(token);
                if (reply.Error != null) throw new InvalidOperationException(AiErrorExplainer.Explain(agent.Target, reply.Error, agent.Model).Message);
                if (string.IsNullOrWhiteSpace(reply.Text)) throw new InvalidOperationException("A IA retornou uma resposta vazia.");
                return reply.Text;
            }
            // Ação pedida pela pessoa é uma conversa própria. As páginas recusam chamadas
            // efêmeras de bastidores (resumos, roteamento), inclusive ao receber uma ferramenta.
            var isolated = AgentPrompt.Options.None with { Ephemeral = turn?.Target is not (T.Copilot or T.Gemini or T.DeepSeekChat) };
            var run = new ActionRun(target, input, (ask, token) => Call(ask, isolated, token), ct);
            string result = await Task.Run(async () =>
            {
                await RecheckAsync(target, action, ct);
                ct.ThrowIfCancellationRequested();
                if (action.Run is not null) return await action.Run(run);
                // Ações com ferramentas seguem o executor da barra sem abrir uma segunda conversa com o histórico original.
                var files = ActionCatalog.FilesOnly(action) || action.Group is "PowerPoint" or ActionCatalog.Personal ? target.Files : [];
                var scope = new DesktopQuickScope(action, target);
                async Task<DesktopActionResult> ExecuteScoped(DesktopActionRequest request, CancellationToken cancellation)
                {
                    var bound = scope.Bind(request);
                    await RecheckAsync(target, action, cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    return await desktop.ExecuteAsync(scope.Bind(bound), cancellation);
                }
                var options = isolated with
                {
                    Attachments = files, AllowEdits = true,
                    WorkDir = files.Length == 0 ? null : Directory.Exists(files[0]) ? files[0] : Path.GetDirectoryName(files[0]),
                    Desktop = ExecuteScoped,
                    CodexRequest = (method, args, token) => HandleCodexRequestAsync(method, args, token, ct, editable: true),
                    LocalInput = new(action.Agent! + "\n" + input, files, null)
                    {
                        QuickScope = scope,
                        Window = ActionCatalog.FilesOnly(action) ? 0 : target.Window.ToInt64(),
                        WindowPid = ActionCatalog.FilesOnly(action) ? 0 : target.Pid
                    }
                };
                return await Call(ActionCatalog.AgentRequest(action, target, input), options, ct);
            }, ct);
            if (_closing || _commandCts != cts || _currentAnswer != answer) return;
            answer.ActionResult(label, result);
            if (_panelInput != null && input.Length > 0 && input == _panelInput.Text.Trim()) _panelInput.Text = "";
            SetNote(null);
        }
        catch (Exception ex)
        {
            failure = ex;
            if (!_closing && _commandCts == cts && _currentAnswer == answer)
            {
                answer.ActionResult(label, ex is PartialActionException ? ex.Message :
                    ct.IsCancellationRequested || ex is OperationCanceledException ? "Ação interrompida." : "Não foi possível concluir. " + ex.Message);
                SetNote(null);
            }
        }
        finally
        {
            if (activityRun != null)
                _hub.ApiActivity.End(activityId, activityRun, ct.IsCancellationRequested || failure is OperationCanceledException, failure?.Message);
            if (!_closing && _commandCts == cts)
            {
                _commandCts = null;
                _running = false;
                _commandGlow?.SetActive(false);
                UpdateSendIcon();
                DispatcherQueue.TryEnqueue(FollowChatEnd);
            }
            cts.Dispose();
        }
    }
}

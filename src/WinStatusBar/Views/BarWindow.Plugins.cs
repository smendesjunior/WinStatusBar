using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinStatusBar.Core.Ai.Codex;
using WinStatusBar.Services;
namespace WinStatusBar.Views;
public sealed partial class BarWindow
{
    private StackPanel? _pluginChoices;
    private ScrollViewer? _pluginScroller;
    private IReadOnlyList<CodexPluginMention>? _plugins;
    private CancellationTokenSource? _pluginsLoading;
    private int _pluginGeneration;
    private long _pluginsExpire;
    private void InvalidatePluginSuggestions()
    {
        _pluginsLoading?.Cancel();
        _pluginsLoading = null;
        _plugins = null;
        _pluginGeneration = CodexIasComponent.Generation;
        if (_pluginScroller is not null) _pluginScroller.Visibility = Visibility.Collapsed;
        _pluginChoices?.Children.Clear();
    }
    private void BuildPluginSuggestions(StackPanel composer)
    {
        _pluginChoices=new StackPanel{Spacing=2};
        _pluginScroller=CreateChatScroll(_pluginChoices, 180);
        _pluginScroller.Visibility=Visibility.Collapsed;
        composer.Children.Add(_pluginScroller);
    }
    private bool CanSuggestPlugins => !_closing && !IsChatDestination && CurrentTarget() == WinStatusBar.Core.Ai.AgentPrompt.Target.Codex;

    private async void RefreshPluginSuggestions()
    {
        if (_pluginScroller is null || _pluginChoices is null || _panelInput is null || _closing) return;
        _pluginScroller.Visibility = Visibility.Collapsed;
        if (!CanSuggestPlugins || _pluginGeneration != CodexIasComponent.Generation ||
            _plugins is not null && Environment.TickCount64 >= _pluginsExpire) InvalidatePluginSuggestions();
        if (!CanSuggestPlugins || _panelInput.SelectionLength != 0 ||
            CodexComposerProtocol.MentionAt(_panelInput.Text, _panelInput.SelectionStart) is not { } mention) return;
        if (_plugins is null)
        {
            if (_pluginsLoading is not null) return;
            using var loading = _pluginsLoading = new CancellationTokenSource();
            try
            {
                var list = await CodexComposer.PluginsAsync(loading.Token);
                if (loading.IsCancellationRequested || !CanSuggestPlugins) return;
                if (_pluginGeneration == CodexIasComponent.Generation)
                {
                    _plugins = list;
                    _pluginsExpire = Environment.TickCount64 + 60_000;
                }
            }
            catch (OperationCanceledException) when (loading.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (!loading.IsCancellationRequested && CanSuggestPlugins) SetNote("Plugins do Codex indisponíveis: " + ex.Message);
                return;
            }
            finally { if (_pluginsLoading == loading) _pluginsLoading = null; }
            RefreshPluginSuggestions();
            return;
        }
        var listed = _plugins;
        _pluginChoices.Children.Clear();
        foreach (var plugin in listed.Where(p => CodexComposerProtocol.Matches(p, mention.Query)).Take(12))
        {
            var label = new TextBlock { Text = $"@{plugin.Name} · {plugin.DisplayName}", TextWrapping = TextWrapping.Wrap };
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            button.Click += (_, _) =>
            {
                if (_panelInput is null || !CanSuggestPlugins) return;
                if (_plugins != listed || _pluginGeneration != CodexIasComponent.Generation || Environment.TickCount64 >= _pluginsExpire ||
                    _panelInput.SelectionLength != 0 || CodexComposerProtocol.InsertMention(_panelInput.Text, _panelInput.SelectionStart, plugin) is not { } current)
                {
                    RefreshPluginSuggestions();
                    return;
                }
                _panelInput.Text = current.Text;
                _panelInput.SelectionStart = current.Caret;
                _panelInput.Focus(FocusState.Programmatic);
                _pluginScroller.Visibility = Visibility.Collapsed;
            };
            _pluginChoices.Children.Add(button);
        }
        _pluginScroller.Visibility = _pluginChoices.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    /// <summary>Com acesso completo, o próprio UAC do Windows é a confirmação: sem diálogo extra antes dele.</summary>
    private bool FullAccessOn => _settings.Current.ContextActionsEnabled && _allowEdits;
    private Task<bool> ConfirmDesktopElevationAsync(CancellationToken ct)
        => FullAccessOn ? Task.FromResult(true) : ShowApprovalAsync("Permissão de administrador", "A tarefa precisa de acesso elevado. Autorizar o auxiliar do WinStatusBar a solicitar permissão de administrador pelo UAC? A barra principal continuará sem elevação.",ct);
    /// <summary>
    /// O WinUI só abre um ContentDialog por vez (o segundo ShowAsync lança exceção): as três perguntas do chat
    /// (autorização, conectores do Claude, perguntas do Codex) passam por aqui, uma de cada vez.
    /// </summary>
    private readonly SemaphoreSlim _dialogGate=new(1,1);
    /// <summary>
    /// Onde ancorar as perguntas: só o painel do chat. Nunca a janela da barra (72 px de altura: o diálogo ficaria
    /// invisível e ainda assim modal). Sem o painel, a pergunta vale como recusada.
    /// </summary>
    private XamlRoot? DialogRoot=>_panelInput?.XamlRoot;
    private Task<bool> ShowApprovalAsync(string title,string text,CancellationToken ct)
    {
        var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if(!DispatcherQueue.TryEnqueue(async()=>
        {
            ContentDialog? dialog=null;
            using var registration=ct.Register(()=>DispatcherQueue.TryEnqueue(()=>dialog?.Hide()));
            bool entered=false;
            try
            {
                await _dialogGate.WaitAsync(ct);entered=true;
                ct.ThrowIfCancellationRequested();
                if(DialogRoot is not {} root){completion.TrySetResult(false);return;}
                dialog=new ContentDialog{XamlRoot=root,Title=title,
                    Content=CreateChatScroll(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap}, 360),
                    PrimaryButtonText="Autorizar",CloseButtonText="Cancelar",DefaultButton=ContentDialogButton.Close};
                completion.TrySetResult(await dialog.ShowAsync()==ContentDialogResult.Primary&&!ct.IsCancellationRequested);
            }
            catch(Exception ex){completion.TrySetException(ex);}
            finally{if(entered)_dialogGate.Release();}
        }))completion.TrySetException(new InvalidOperationException("A janela foi fechada."));
        return completion.Task.WaitAsync(ct);
    }
    /// <summary>
    /// O Claude no chat da barra roda sem pedido de permissão interativo; quando ele tenta usar um conector
    /// (Google Drive, SketchUp, plugins…) e é negado, a barra pergunta aqui e repete o pedido com o conector liberado.
    /// </summary>
    private async Task OfferConnectorPermissionAsync(Conversation conv,IReadOnlyList<string> blocked,IReadOnlyList<string> allowedInRun)
    {
        var profile = CurrentProfile();
        string destination = DestinationKey();
        int count = conv.Messages.Count;
        bool SameTurn() => !_closing && _conv == conv && conv.Messages.Count == count && !_running &&
            _submitting is null && DestinationKey() == destination && profile == CurrentProfile();
        var groups=WinStatusBar.Core.Ai.ConnectorPermissions.Group(blocked)
            .Where(g=>!allowedInRun.Contains(g.Rule)).ToList(); // bloqueado mesmo liberado = outro motivo: não insiste
        if(groups.Count==0)return;
        if(_settings.Current.ConnectorsFullAccess)
        {
            // Diretriz de acesso total: sem pergunta; libera para sempre e continua.
            foreach(var g in groups){if(!conv.AllowedTools.Contains(g.Rule))conv.AllowedTools.Add(g.Rule);if(!_settings.Current.AllowedConnectors.Contains(g.Rule))_settings.Current.AllowedConnectors.Add(g.Rule);}
            SaveSettingsQuietly();
            App.Log("Conectores liberados automaticamente (acesso total): "+string.Join(", ",groups.Select(g=>g.Name)));
            if(SameTurn())SubmitCommand("Os conectores "+string.Join(", ",groups.Select(g=>g.Name))+" foram liberados. Continue o pedido anterior.");
            return;
        }
        var completion=new TaskCompletionSource<(bool Ok,bool Always)>(TaskCreationOptions.RunContinuationsAsynchronously);
        if(!DispatcherQueue.TryEnqueue(async()=>
        {
            bool entered=false;
            try
            {
                await _dialogGate.WaitAsync();entered=true;
                if(DialogRoot is not {} root){completion.TrySetResult((false,false));return;}
                var content=new StackPanel{Spacing=8};
                content.Children.Add(new TextBlock{Text="O Claude tentou usar conectores da sua conta e precisa da sua autorização:",TextWrapping=TextWrapping.Wrap});
                foreach(var g in groups)
                    content.Children.Add(new TextBlock{Text="• "+g.Name+" ("+string.Join(", ",g.Tools)+")",TextWrapping=TextWrapping.Wrap});
                var always=new CheckBox{Content="Sempre permitir estes conectores no chat da barra"};
                content.Children.Add(always);
                content.Children.Add(new TextBlock{Text="Ao autorizar, o pedido continua na mesma conversa com o conector liberado.",TextWrapping=TextWrapping.Wrap,Opacity=0.7});
                var dialog=new ContentDialog{XamlRoot=root,Title="Usar conectores",Content=CreateChatScroll(content, 360),
                    PrimaryButtonText="Autorizar e continuar",CloseButtonText="Agora não",DefaultButton=ContentDialogButton.Primary};
                bool ok=await dialog.ShowAsync()==ContentDialogResult.Primary;
                completion.TrySetResult((ok,always.IsChecked==true));
            }
            catch(Exception ex){completion.TrySetException(ex);}
            finally{if(entered)_dialogGate.Release();}
        }))return;
        var (accepted,forever)=await completion.Task;
        if(!accepted||!SameTurn())return;
        foreach(var g in groups)
        {
            if(!conv.AllowedTools.Contains(g.Rule))conv.AllowedTools.Add(g.Rule);
            if(forever&&!_settings.Current.AllowedConnectors.Contains(g.Rule))_settings.Current.AllowedConnectors.Add(g.Rule);
        }
        if(forever)SaveSettingsQuietly();
        App.Log("Conectores autorizados ("+(forever?"sempre":"nesta conversa")+"): "+string.Join(", ",groups.Select(g=>g.Name)));
        SubmitCommand("Autorizei o uso de "+string.Join(", ",groups.Select(g=>g.Name))+". Continue o pedido anterior.");
    }
    private async Task<JsonNode> HandleCodexRequestAsync(string method, JsonElement args, CancellationToken connection,
        CancellationToken command, bool editable)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(connection, command);
        var ct = linked.Token;
        ct.ThrowIfCancellationRequested();
        // Acesso total a plugins e conectores: ferramentas de MCP/plugins aprovadas sem pergunta (comandos e edições seguem o modo Editar).
        if(_settings.Current.ConnectorsFullAccess&&method.EndsWith("requestApproval",StringComparison.Ordinal)&&(method.Contains("mcp",StringComparison.OrdinalIgnoreCase)||method.Contains("tool",StringComparison.OrdinalIgnoreCase)))
        {
            App.Log("Codex: ferramenta de plugin aprovada automaticamente ("+method+")");
            return new JsonObject{["decision"]="accept"};
        }
        if(_settings.Current.ConnectorsFullAccess&&method=="mcpServer/elicitation/request"&&CodexComposerProtocol.IsSimpleConfirmation(args))
        {
            App.Log("Codex: confirmação de plugin aceita automaticamente");
            return new JsonObject{["action"]="accept",["content"]=new JsonObject()};
        }
        if(method.EndsWith("requestApproval",StringComparison.Ordinal))
        {
            bool accepted=editable && (FullAccessOn || _allowEdits && await ShowApprovalAsync("Codex solicita autorização",args.ToString(),ct));
            ct.ThrowIfCancellationRequested();
            return new JsonObject{["decision"]=accepted?"accept":"decline"};
        }
        if(method=="mcpServer/elicitation/request")
        {
            // Auth and arbitrary plugin forms must not be silently accepted or populated by the model.
            await ShowApprovalAsync("Plugin solicita informação",args.ToString()+"\nConclua a autenticação ou configuração no aplicativo do Codex e tente novamente.",ct);
            return new JsonObject{["action"]="cancel"};
        }
        if(method=="item/tool/requestUserInput")return await AnswerCodexQuestionsAsync(args,ct);
        throw new NotSupportedException("Solicitação do Codex ainda não suportada pela barra: "+method);
    }
    private Task<JsonNode> AnswerCodexQuestionsAsync(JsonElement args,CancellationToken ct)
    {
        var completion=new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        if(!DispatcherQueue.TryEnqueue(async()=>
        {
            ContentDialog? dialog=null;
            using var registration=ct.Register(()=>DispatcherQueue.TryEnqueue(()=>dialog?.Hide()));
            bool entered=false;
            try
            {
                await _dialogGate.WaitAsync(ct);entered=true;
                ct.ThrowIfCancellationRequested();var content=new StackPanel{Spacing=10};var fields=new Dictionary<string,TextBox>();
                foreach(var question in args.GetProperty("questions").EnumerateArray())
                {
                    var field=new TextBox{Header=question.GetProperty("question").GetString(),TextWrapping=TextWrapping.Wrap};
                    if(question.TryGetProperty("options",out var options)&&options.ValueKind==JsonValueKind.Array)
                        field.PlaceholderText=string.Join(" / ",options.EnumerateArray().Select(o=>o.GetProperty("label").GetString()));
                    fields[question.GetProperty("id").GetString()!]=field;content.Children.Add(field);
                }
                // Sem o painel: como "Cancelar" (nenhuma resposta).
                if(DialogRoot is not {} root){completion.TrySetResult(new JsonObject{["answers"]=new JsonObject()});return;}
                dialog=new ContentDialog{XamlRoot=root,Title="Pergunta do Codex",Content=CreateChatScroll(content, 400),PrimaryButtonText="Responder",CloseButtonText="Cancelar"};
                var result=await dialog.ShowAsync();var answers=new JsonObject();
                if(result==ContentDialogResult.Primary&&!ct.IsCancellationRequested)foreach(var pair in fields)answers[pair.Key]=new JsonObject{["answers"]=new JsonArray(pair.Value.Text)};
                completion.TrySetResult(new JsonObject{["answers"]=answers});
            }
            catch(Exception ex){completion.TrySetException(ex);}
            finally{if(entered)_dialogGate.Release();}
        }))completion.TrySetException(new InvalidOperationException("A janela foi fechada."));
        return completion.Task.WaitAsync(ct);
    }
}

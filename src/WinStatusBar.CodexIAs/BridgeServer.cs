using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace CodexIAs;

/// <summary>
/// Resposta das IAs do componente (modelos codexias-*) no formato de streaming da Responses API, que o Codex espera.
/// Chamado pelo encaminhador (Gateway) na própria conexão do Codex.
/// </summary>
public static partial class BridgeServer
{

    /// <summary>Conexão encerrada pelo outro lado (o Codex parou o pedido).</summary>
    internal static bool Closed(Socket socket)
    {
        try { return socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0; }
        catch { return true; }
    }

    internal static Task PlainAsync(Stream stream, int code, string message)
        => JsonAsync(stream, new JsonObject { ["error"] = new JsonObject { ["message"] = message, ["type"] = "local_gateway_error" } }, code);

    internal static async Task JsonAsync(Stream stream, JsonNode body, int code = 200, CancellationToken ct = default)
    {
        byte[] data = Encoding.UTF8.GetBytes(body.ToJsonString());
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {(code == 200 ? "OK" : "Error")}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n"), ct);
        await stream.WriteAsync(data, ct);
    }

    /// <summary>
    /// Compactação pedida pelo Codex com um modelo da barra escolhido: um resumo com o pacote de passagem (falas, ações e
    /// resultados, inclusive de outros modelos) e as últimas falas originais. Antes só ficavam as 6 últimas falas, e o
    /// trabalho feito até ali sumia da conversa.
    /// </summary>
    internal static JsonObject Compact(JsonNode payload)
    {
        var c = ConversationReader.Read(payload);
        var all = c.History.ToList();
        if (c.Prompt.Length > 0) all.Add((c.PromptIsResult ? ConversationReader.Result : "user", c.Prompt));
        var output = new JsonArray();
        string summary = ConversationReader.Transcript(all, CompactChars);
        if (summary.Length > 0)
            output.Add(new JsonObject
            {
                ["type"] = "message", ["role"] = "user",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "input_text", ["text"] = "[Resumo da conversa até aqui, feito pela WinStatusBar ao compactar]\n" + summary }),
            });
        if (payload["input"] is JsonArray input)
            foreach (var item in input.Where(i => i?["type"]?.GetValue<string>() == "message" && i["role"]?.GetValue<string>() is "user" or "assistant"
                         && !ConversationReader.IsInjectedContext(TextOf(i))).TakeLast(4))
                output.Add(item!.DeepClone());
        return new JsonObject { ["output"] = output };
    }

    /// <summary>Tamanho do resumo da compactação (caracteres).</summary>
    internal const int CompactChars = 40000;

    private static string TextOf(JsonNode item)
        => item["content"] is JsonArray parts ? string.Join("\n", parts.Select(p => p?["text"]?.GetValue<string>() ?? "")).Trim()
            : item["content"] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";

    /// <summary>A IA pode pedir ações ao Codex (só texto): Qira e o Claude com comandos agem por conta própria.</summary>
    internal static bool UsesActions((IProvider Provider, AiModel Model)? target, bool commands)
        => target is { } t && t.Provider is not Providers.QiraProvider && !(t.Provider is Providers.ClaudeProvider && commands);

    [GeneratedRegex(@"^\s*\*[^*\n]+\*\s*$")] private static partial Regex StatusLine();
    /// <summary>Linha de estado em itálico ("*Preparando…*"): não é resposta.</summary>
    public static bool IsStatusLine(string text) => StatusLine().IsMatch(text);

    /// <summary>Esforço pedido no seletor do Codex ("none" ou ausente = padrão da IA).</summary>
    public static string? EffortOf(JsonNode payload)
        => payload["reasoning"] is JsonObject reasoning && reasoning["effort"] is JsonValue value && value.TryGetValue<string>(out var e)
           && e.Length > 0 && e != "none" ? e : null;

    /// <summary>Erro de formato do pedido (um campo veio com outro tipo): antes de qualquer resposta, vira um 400 curto.</summary>
    internal static bool BadShape(Exception ex)
        => ex is InvalidOperationException or FormatException or InvalidCastException or KeyNotFoundException or ArgumentException
            or NullReferenceException or IndexOutOfRangeException;

    internal const string BadShapeMessage = "Invalid request format";

    /// <summary>Intervalo do aviso "ainda trabalhando" (response.in_progress) nos silêncios; trocável só nos testes.</summary>
    internal static TimeSpan KeepAliveInterval { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>Com os comandos do Claude ligados, quanto o Claude segue rodando depois que o Codex fecha a conexão (para uma repetição se juntar).</summary>
    internal static TimeSpan CloseGrace { get; set; } = TimeSpan.FromSeconds(60);
    /// <summary>
    /// Andamento do Claude como itens "reasoning". Conferência C1 (10/11/2026): o codex exec aceita e mostra os itens
    /// (REASONING = PASS-default), mas no turno seguinte da mesma conversa com um GPT o Codex reenvia esses itens à OpenAI
    /// sem encrypted_content (OPENAI-HISTORY = unsafe), o que pode quebrar a conversa; fica só o aviso "ainda trabalhando".
    /// </summary>
    internal static bool ProgressAsReasoning { get; set; } = false;
    private static int _reasoningNoticeLogged;

    /// <summary>Responde um pedido do Codex para um modelo do componente, em streaming, vigiando a conexão.</summary>
    internal static async Task RespondAsync(Stream stream, Socket socket, string slug, (IProvider Provider, AiModel Model)? target, JsonNode payload, CancellationToken stop)
    {
        bool commands = target is { Provider: Providers.ClaudeProvider } && BarSettings.ClaudeCommands;
        using var run = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var finished = new CancellationTokenSource();
        var connection = new BridgeConnection(run, keepRunning: commands);
        // Vigia a conexão: se o Codex parar o pedido, a IA para também (sem esperar a próxima escrita). Evita, por
        // exemplo, gastar um crédito do Qira depois que a pessoa desistiu. Com os comandos do Claude ligados, espera 60 s
        // antes de cancelar: o Codex costuma repetir o pedido, que se junta à execução em andamento.
        var watcher = Task.Run(async () =>
        {
            try
            {
                while (!finished.IsCancellationRequested && !run.IsCancellationRequested && !connection.Lost)
                {
                    await Task.Delay(1000, finished.Token);
                    if (!finished.IsCancellationRequested && Closed(socket))
                    {
                        Log.Write(commands ? "O Codex encerrou o pedido; o Claude continua por 60 s à espera de uma repetição"
                            : "O Codex encerrou o pedido; a IA foi interrompida");
                        connection.Lose();
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
        try { await RespondCoreAsync(stream, slug, target, payload, commands, run, connection); }
        finally
        {
            finished.Cancel();
            try { await watcher; } catch { }
        }
    }

    internal static async Task RespondCoreAsync(Stream stream, string slug, (IProvider Provider, AiModel Model)? target, JsonNode payload,
        bool commands, CancellationTokenSource run, BridgeConnection connection)
    {
        Conversation conversation;
        try { conversation = ConversationReader.Read(payload); }
        catch (Exception ex) when (BadShape(ex))
        {
            // Nada foi escrito ainda: um 400 curto em vez de fechar a conexão sem resposta (o Codex só veria a queda).
            Log.Write("Pedido com formato inesperado: " + ex.GetType().Name);
            await PlainAsync(stream, 400, BadShapeMessage);
            return;
        }
        bool actions = conversation.Actions && UsesActions(target, commands);
        if (!actions) conversation = conversation with { Actions = false };
        string responseId = "resp_cdx_" + Guid.NewGuid().ToString("N");
        bool streaming = payload["stream"] is JsonValue streamValue && streamValue.TryGetValue<bool>(out bool streamOn) && streamOn;
        bool appendOnly = target?.Provider is Providers.ApiProvider or Providers.LocalProvider or Providers.AntigravityProvider
            || target?.Provider is Providers.ClaudeProvider && commands;
        var updates = new BridgeUpdates(streaming && appendOnly);
        using var send = CancellationTokenSource.CreateLinkedTokenSource(run.Token);

        async Task WriteAsync(byte[] bytes)
        {
            if (connection.Lost || run.IsCancellationRequested) return;
            send.CancelAfter(TimeSpan.FromSeconds(30));
            try { await stream.WriteAsync(bytes, send.Token); await stream.FlushAsync(send.Token); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { connection.Lose(); }
            finally { send.CancelAfter(Timeout.InfiniteTimeSpan); }
        }

        async Task Event(JsonObject data)
        {
            if (!streaming || connection.Lost || run.IsCancellationRequested) return;
            byte[] bytes = Encoding.UTF8.GetBytes($"event: {data["type"]}\ndata: {data.ToJsonString()}\n\n");
            await WriteAsync(bytes);
        }
        JsonObject Response(string status, JsonArray? output = null) => new()
        {
            ["id"] = responseId, ["object"] = "response", ["created_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ["status"] = status,
            ["model"] = slug, ["output"] = output ?? new JsonArray(),
        };
        var response = new ResponseStream(Event, appendOnly);

        if (streaming)
        {
            await WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n"));
            await Event(new() { ["type"] = "response.created", ["response"] = Response("in_progress") });
            await response.StartAsync();
        }

        // Um único escritor: os trechos chegam de qualquer thread; pausas recebem "in_progress" a cada KeepAliveInterval,
        // para o Codex não desistir por inatividade.
        var writer = Task.Run(async () =>
        {
            var reader = updates.Reader;
            while (true)
            {
                var wait = reader.WaitToReadAsync(run.Token).AsTask();
                while (!wait.IsCompleted)
                {
                    try { await wait.WaitAsync(KeepAliveInterval, run.Token); }
                    catch (TimeoutException) { await Event(new() { ["type"] = "response.in_progress", ["response"] = Response("in_progress") }); }
                }
                if (!await wait) return;
                if (reader.TryRead(out var text))
                {
                    string latest = commands ? text.TrimEnd() : text.Trim();
                    await response.TextAsync(actions ? ActionProtocol.Visible(latest).TrimEnd() : latest);
                }
            }
        });

        string name = target?.Model.DisplayName ?? slug;
        Answer result;
        if (target is null) result = new("", "Modelo indisponível neste PC: " + slug + ". Na WinStatusBar, abra Configurações › Codex e modelos e clique em Verificar e atualizar.");
        else if (conversation.Prompt.Length == 0) result = new("", "Nenhuma mensagem para enviar.");
        else
        {
            var (provider, model) = target.Value;
            string? effort = EffortOf(payload);
            if (effort is not null && model.Efforts.Count > 0 && !model.Efforts.Contains(effort)) effort = model.DefaultEffort;
            if (model.Efforts.Count == 0) effort = null;
            Log.Write($"Pedido: {model.DisplayName}{(effort is null ? "" : " · esforço " + effort)}{(commands ? " · com comandos" : "")}");
            if (commands && !ProgressAsReasoning && Interlocked.Exchange(ref _reasoningNoticeLogged, 1) == 0)
                Log.Write("Andamento do Claude no Codex: só o aviso \"ainda trabalhando\" (o raciocínio fica desligado)");
            Action<string> onText = updates.Publish;
            Action<string> onStatus = _ => { };
            var started = DateTime.UtcNow;
            try
            {
                Task<Answer> Start(Action<string> text, Action<string> status, Action submitted, CancellationToken token) => provider switch
                {
                    Providers.ClaudeProvider claude => claude.RunTrackedAsync(model, effort, conversation, text, status, commands, submitted, token),
                    Providers.QiraProvider qira => qira.RunTrackedAsync(model, conversation, text, submitted, token),
                    _ => provider.RunAsync(model, effort, conversation, text, s => { submitted(); status(s); }, token),
                };
                var registry = ClaudeRunRegistry.Shared;
                string? group = conversation.Key is { Length: > 0 } id ? provider.Name + ":" + id : null;
                if (provider is Providers.ClaudeProvider && !commands) registry.RevokeChangedScope(group, null);
                result = (commands || provider is Providers.QiraProvider) && ClaudeRunRegistry.KeyOf(slug, effort, conversation) is { } key
                    ? await registry.RunAsync(key, Start, onText, onStatus, run.Token, group, ConversationIdentity.Scope(conversation))
                    : await Start(onText, onStatus, () => { }, run.Token);
            }
            catch (OperationCanceledException) { result = new(updates.Latest, "Interrompido"); }
            catch (Exception ex) { result = new(updates.Latest, ex.Message); }
            Log.Write($"Resposta: {model.DisplayName} em {(DateTime.UtcNow - started).TotalSeconds:0.0} s{(result.Error is null ? "" : " · " + result.Error)}");
        }
        updates.Complete();
        try { await writer; } catch (OperationCanceledException) { }
        if (run.IsCancellationRequested || connection.Lost) return;

        // Falhas viram texto da resposta: o Codex repetiria o pedido várias vezes se recebesse "response.failed".
        string answer = IsStatusLine(result.Text) ? "" : result.Text;
        string final = result.Error is { Length: > 0 } error
            ? (string.IsNullOrWhiteSpace(answer) ? "" : answer.TrimEnd() + "\n\n") + "⚠ " + name + ": " + error
            : answer;
        JsonArray items;
        if (actions && result.Error is null && ActionProtocol.Parse(answer) is { } step)
        {
            if (ActionProtocol.StepsSinceUser(conversation) + 1 > ActionProtocol.MaxSteps)
            {
                Log.Write($"Ações: limite de {ActionProtocol.MaxSteps} por mensagem atingido; a ação pedida não foi executada");
                items = await response.FinishAsync((step.Text.Length > 0 ? step.Text + "\n\n" : "")
                    + $"⚠ {name}: limite de {ActionProtocol.MaxSteps} ações seguidas atingido. Mande \"continue\" para seguir.");
            }
            else
            {
                Log.Write($"Ação pedida por {name}: {step.Action.Kind}");
                items = await response.FinishWithCallAsync(step.Text, ActionProtocol.CallItem(step.Action, conversation.Cwd));
            }
        }
        else items = await response.FinishAsync(final); // sem ação válida, o texto volta inteiro (o corte era só durante a chegada)
        var done = Response("completed", items);
        done["usage"] = UsageReport.Json(result.Usage, conversation, final);
        if (!streaming)
        {
            send.CancelAfter(TimeSpan.FromSeconds(30));
            try { await JsonAsync(stream, done, ct: send.Token); }
            catch (OperationCanceledException) { connection.Lose(); }
            return;
        }
        await Event(new() { ["type"] = "response.completed", ["response"] = done });
    }
}

/// <summary>Cada atualização substitui a anterior. Um aviso de andamento nunca descarta o último texto recebido.</summary>
internal sealed class BridgeUpdates(bool streamSnapshots = true)
{
    private readonly Channel<string> _channel = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
        { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private string _latest = "";
    internal string Latest => Volatile.Read(ref _latest);
    internal ChannelReader<string> Reader => _channel.Reader;
    internal void Publish(string text)
    {
        if (BridgeServer.IsStatusLine(text)) return;
        Volatile.Write(ref _latest, text);
        // Se a página pode revisar o texto, os retratos ainda não visíveis não devem adiar os avisos de atividade.
        if (streamSnapshots) _channel.Writer.TryWrite(text);
    }
    internal void Complete() => _channel.Writer.TryComplete();
}

/// <summary>A conexão com o Codex: perdida, cancela a execução na hora, ou (comandos do Claude ligados) depois de <see cref="BridgeServer.CloseGrace"/>.</summary>
internal sealed class BridgeConnection(CancellationTokenSource run, bool keepRunning)
{
    private int _lost;
    public bool Lost => Volatile.Read(ref _lost) == 1;

    public void Lose()
    {
        if (Interlocked.Exchange(ref _lost, 1) == 1) return;
        try
        {
            if (keepRunning) run.CancelAfter(BridgeServer.CloseGrace);
            else run.Cancel();
        }
        catch (ObjectDisposedException) { }
    }
}

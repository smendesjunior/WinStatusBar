using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
namespace WinStatusBar.Core.Ai.Codex;
public static class CodexComposer
{
    public static async Task<IReadOnlyList<CodexPluginMention>> PluginsAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var rpc = await CodexComposerConnection.OpenAsync(timeout.Token);
        return CodexComposerProtocol.ReadPlugins(await rpc.CallAsync("plugin/list", new JsonObject(), timeout.Token));
    }
    /// <summary>
    /// Nome da conversa no app Codex pelo método oficial do servidor (thread/name/set): as conversas da barra ficam no
    /// histórico local do Codex e, com o nome, aparecem legíveis na barra lateral do app.
    /// </summary>
    public static async Task<bool> SetThreadNameAsync(string threadId, string name, CancellationToken ct)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            await using var connection = await CodexComposerConnection.OpenAsync(deadline.Token);
            await connection.CallAsync("thread/name/set", new JsonObject { ["threadId"] = threadId, ["name"] = name }, deadline.Token);
            return true;
        }
        catch { return false; }
    }

    public static Task<AgentPrompt.Result> RunAsync(string prompt, string? model, string? effort,
        AgentPrompt.Options options, Action<string> onText, CancellationToken ct)
        => RunAsync(prompt, model, effort, options, onText, ct, CodexComposerConnection.OpenAsync);

    internal static async Task<AgentPrompt.Result> RunAsync(string prompt, string? model, string? effort,
        AgentPrompt.Options options, Action<string> onText, CancellationToken ct,
        Func<CancellationToken, Task<CodexComposerConnection>> open)
    {
        if (options.CheckProjectDirectories() is { } missing) return missing;
        string? session = options.ResumeSession;
        var mentionNames = CodexComposerProtocol.PluginMentionNames(options.DesktopFeedback ? "" : options.LocalInput?.Text ?? prompt);
        // Thread nova no meio de uma conversa da barra (veio de outra IA): a conversa vai como contexto.
        if (session is null) prompt = ConversationHandoff.WithTranscript(prompt, options.History);
        var text = new StringBuilder();
        var media = new List<string>(); // imagens geradas pela ferramenta de imagem do Codex (item imageGeneration)
        string Visible() => media.Count == 0 ? text.ToString() : (text.Length > 0 ? text + "\n\n" : "") + string.Join("\n\n", media);
        try
        {
            await using var rpc = await open(ct);
            rpc.Request = options.CodexRequest;
            string cwd = options.WorkDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var roots = (options.ExtraDirs ?? []).Select(d => Path.TrimEndingDirectorySeparator(Path.GetFullPath(d)))
                .Where(d => !string.Equals(d, Path.TrimEndingDirectorySeparator(Path.GetFullPath(cwd)), StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var config = new JsonObject { ["web_search"] = options.Web ? "live" : "disabled" };
            if (roots.Length > 0 && options.AllowEdits && !options.Unrestricted)
                config["sandbox_workspace_write"] = new JsonObject { ["writable_roots"] = JsonSerializer.SerializeToNode(roots) };
            var settings = new JsonObject { ["cwd"] = cwd, ["model"] = model, ["approvalPolicy"] = options.Unrestricted ? "never" : "on-request",
                ["sandbox"] = options.Unrestricted ? "danger-full-access" : options.AllowEdits ? "workspace-write" : "read-only", ["config"] = config };
            // Instruções do executor como desenvolvedor: o app Codex mostra só o pedido do usuário no histórico.
            if (options.SystemPrompt is { Length: > 0 } system) settings["developerInstructions"] = system;
            if (options.BaseInstructions is { Length: > 0 } baseText) settings["baseInstructions"] = baseText;
            if (session is not null) settings["threadId"] = session;
            else settings["ephemeral"] = options.Ephemeral;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            var opened = await rpc.CallAsync(session is null ? "thread/start" : "thread/resume", settings, deadline.Token);
            if (opened.ValueKind != JsonValueKind.Object || !opened.TryGetProperty("thread", out var thread)
                || CodexParsers.Str(thread, "id") is not { Length: > 0 } openedId || session is not null && session != openedId)
                throw new IOException("O Codex não confirmou a conversa solicitada.");
            session = openedId;
            IReadOnlyList<CodexPluginMention> plugins = [];
            if (mentionNames.Count > 0) plugins = CodexComposerProtocol.ReadPlugins(await rpc.CallAsync("plugin/list", new JsonObject(), deadline.Token));
            string withFiles = options.Attachments.Count == 0 ? prompt : prompt + "\n\nAnexos:\n" + string.Join("\n", options.Attachments);
            if (roots.Length > 0) withFiles += "\n\nOutras pastas do projeto:\n" + string.Join("\n", roots);
            var turnArgs = new JsonObject { ["threadId"] = session, ["input"] = CodexComposerProtocol.BuildInput(withFiles, options.Attachments, plugins, mentionNames) };
            if (model is not null) turnArgs["model"] = model;
            if (effort is not null) turnArgs["effort"] = effort;
            // O servidor pode publicar eventos antes da resposta de turn/start. Só consumi-los depois
            // de conhecer o identificador, mantendo a ordem e um limite para a fila.
            var notifications = Channel.CreateBounded<(string Method, JsonElement Args)>(1024);
            rpc.Notification += (method, args) =>
            {
                if (method == "connection/closed")
                    notifications.Writer.TryComplete(new IOException("A conexão com o Codex foi encerrada."));
                else if (method is "item/agentMessage/delta" or "item/completed" or "turn/completed"
                    && CodexParsers.Str(args, "threadId") == session && !notifications.Writer.TryWrite((method, args)))
                    notifications.Writer.TryComplete(new IOException("Muitos eventos do Codex aguardando leitura."));
            };

            ct.ThrowIfCancellationRequested();
            using var startDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var starting = rpc.CallAsync("turn/start", turnArgs, startDeadline.Token);
            string? turnId = null;
            const string uncertain = "O Codex não confirmou o início do turno. Confira a conversa antes de reenviar.";
            try
            {
                JsonElement started;
                try { started = await starting.WaitAsync(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (CodexComposerConnection.RequestRejected) { throw; }
                catch (Exception ex) { return new(Visible(), session, ex.Message) { Notice = uncertain }; }
                turnId = TurnId(started);
                if (turnId is null) return new(Visible(), session, uncertain) { Notice = uncertain };
                var done = new HashSet<string>(StringComparer.Ordinal);
                var messages = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
                await foreach (var (method, args) in notifications.Reader.ReadAllAsync(ct))
                {
                    ct.ThrowIfCancellationRequested();
                    if (method == "turn/completed")
                    {
                        if (TurnId(args) != turnId) continue;
                        var turn = args.GetProperty("turn");
                        string? error = turn.TryGetProperty("error", out var e) && e.ValueKind != JsonValueKind.Null ? e.ToString() : null;
                        if (CodexParsers.Str(turn, "status") == "interrupted") error = "Interrompido";
                        return new(Visible(), session, error);
                    }
                    if (CodexParsers.Str(args, "turnId") != turnId) continue;
                    if (method == "item/agentMessage/delta")
                    {
                        if (CodexParsers.Str(args, "itemId") is not { Length: > 0 } key || done.Contains(key)
                            || CodexParsers.Str(args, "delta") is not { } delta) continue;
                        if (!messages.TryGetValue(key, out var message)) messages[key] = message = new StringBuilder();
                        text = message.Append(delta);
                        onText(Visible());
                    }
                    else if (args.TryGetProperty("item", out var item) && CodexParsers.Str(item, "id") is { Length: > 0 } key
                        && done.Add(key))
                    {
                        messages.Remove(key);
                        if (CodexParsers.Str(item, "type") == "agentMessage" && CodexParsers.Str(item, "text") is { } final)
                        {
                            text = new StringBuilder(final);
                            onText(Visible());
                        }
                        else if (CodexParsers.Str(item, "type") == "imageGeneration" && GeneratedImage.FromCodexItem(item) is { } image)
                        {
                            media.Add(image);
                            onText(Visible());
                        }
                    }
                }
                throw new IOException("A conexão com o Codex foi encerrada.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Um envio já iniciado não é repetido. Aguarda brevemente o ID antes de interromper,
                // sem tomar por nosso um turno de outra origem anunciado em turn/started.
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    turnId ??= TurnId(await starting.WaitAsync(TimeSpan.FromSeconds(2)));
                    if (turnId is not null)
                        await rpc.CallAsync("turn/interrupt", new JsonObject { ["threadId"] = session, ["turnId"] = turnId }, quick.Token);
                    else return new(Visible(), session, "Interrompido") { Notice = uncertain };
                }
                catch
                {
                    startDeadline.Cancel();
                    return new(Visible(), session, "Interrompido")
                    {
                        Notice = turnId is null ? uncertain : "O Codex não confirmou a interrupção. Confira a conversa antes de reenviar."
                    };
                }
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new(Visible(), session, "Interrompido"); }
        catch (OperationCanceledException) { return new(Visible(), session, "Tempo esgotado ao consultar o Codex"); }
        catch (Exception ex) { return new(Visible(), session, ex.Message); }
    }

    private static string? TurnId(JsonElement result) =>
        result.ValueKind == JsonValueKind.Object && result.TryGetProperty("turn", out var turn)
            && CodexParsers.Str(turn, "id") is { Length: > 0 } id ? id : null;
}

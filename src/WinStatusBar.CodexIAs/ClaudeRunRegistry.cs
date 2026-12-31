namespace CodexIAs;

/// <summary>
/// Pedidos que podem executar ações (Claude com comandos e Qira). Repetições se juntam à execução ou recebem a resposta
/// por 10 min. Se o envio ocorreu e o resultado ficou incerto, só o resumo da chave permanece em memória até a saída.
/// </summary>
internal sealed class ClaudeRunRegistry
{
    public static ClaudeRunRegistry Shared { get; } = new();
    public static readonly TimeSpan ReadyWindow = TimeSpan.FromMinutes(10);
    internal Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> _uncertain = new(StringComparer.Ordinal);
    private const string Uncertain = "O pedido pode ter executado ações. Verifique o resultado antes de enviar um novo pedido.";

    private sealed record Subscriber(Action<string> OnText, Action<string> OnStatus);

    private sealed class Entry(string? group, string? scope)
    {
        public readonly string? Group = group;
        public readonly string? Scope = scope;
        public bool Submitted;
        public readonly List<string> Statuses = [];
        public readonly List<Subscriber> Subscribers = [];
        public readonly CancellationTokenSource Cts = new();
        public string? LastText;
        public Answer? Result;
        public DateTime? FinishedAt;
        public Task<Answer> Run = Task.FromResult(new Answer("", null));
    }

    /// <summary>Chave do pedido: a conversa do Codex mais o resumo do conteúdo; null sem conversa (roda direto).</summary>
    public static string? KeyOf(string slug, string? effort, Conversation conversation)
    {
        if (string.IsNullOrEmpty(conversation.Key) && string.IsNullOrEmpty(conversation.RequestId)) return null;
        return ConversationIdentity.Hash(new
        {
            context = ConversationIdentity.History(slug, conversation), effort, conversation.Prompt,
            conversation.PromptIsResult, conversation.RequestId,
        });
    }

    internal void RevokeChangedScope(string? group, string? scope)
    {
        if (string.IsNullOrEmpty(group)) return;
        lock (_gate)
            foreach (var entry in _entries.Values)
                if (entry.Group == group && entry.Scope != scope && entry.Result is null)
                    _ = entry.Cts.CancelAsync();
    }

    public Task<Answer> RunAsync(string key, Func<Action<string>, Action<string>, CancellationToken, Task<Answer>> start,
        Action<string> onText, Action<string> onStatus, CancellationToken ct)
        => RunAsync(key, (text, status, submitted, token) => start(text, s => { submitted(); status(s); }, token), onText, onStatus, ct);

    public async Task<Answer> RunAsync(string key, Func<Action<string>, Action<string>, Action, CancellationToken, Task<Answer>> start,
        Action<string> onText, Action<string> onStatus, CancellationToken ct, string? group = null, string? scope = null)
    {
        if (ct.IsCancellationRequested) return new("", "Interrompido");
        var me = new Subscriber(onText, onStatus);
        Entry entry;
        List<string> replayStatuses = [];
        string? replayText = null;
        Answer? ready = null;
        bool joined = false;
        Task<Answer>? stopping = null;
        lock (_gate)
        {
            RevokeChangedScope(group, scope);
            if (_uncertain.Contains(key)) return new("", Uncertain);
            var now = Clock();
            foreach (var old in _entries.Where(e => e.Value.FinishedAt is { } f && now - f > ReadyWindow).Select(e => e.Key).ToList())
                _entries.Remove(old);
            if (_entries.TryGetValue(key, out var existing))
            {
                entry = existing;
                if (entry.Cts.IsCancellationRequested && entry.Result is null && !entry.Submitted)
                    stopping = entry.Run;
                else
                {
                    replayStatuses = [.. entry.Statuses];
                    replayText = entry.LastText;
                    if (entry.Result is { } done) ready = done;
                    else { entry.Subscribers.Add(me); joined = true; }
                }
            }
            else
            {
                entry = new Entry(group, scope);
                entry.Subscribers.Add(me);
                _entries[key] = entry;
                var created = entry;
                entry.Run = Task.Run(async () =>
                {
                    void Submitted()
                    {
                        lock (_gate)
                        {
                            created.Cts.Token.ThrowIfCancellationRequested();
                            created.Submitted = true;
                        }
                    }
                    Answer answer;
                    try
                    {
                        created.Cts.Token.ThrowIfCancellationRequested();
                        answer = await start(t => Fan(created, text: t), s => Fan(created, status: s), Submitted, created.Cts.Token);
                    }
                    catch (OperationCanceledException) { answer = new(created.LastText ?? "", "Interrompido"); }
                    catch (Exception ex) { answer = new(created.LastText ?? "", ex.Message); }
                    return Settle(key, created, answer);
                });
            }
        }
        if (stopping is not null)
        {
            // Não começa outra execução enquanto a anterior, cancelada antes do envio, ainda está saindo.
            try { await stopping.WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return new("", "Interrompido"); }
            return await RunAsync(key, start, onText, onStatus, ct, group, scope).ConfigureAwait(false);
        }
        if (replayStatuses.Count > 0 || replayText is not null || ready is not null)
        {
            foreach (var s in replayStatuses) onStatus(s);
            if (replayText is not null) onText(replayText);
        }
        if (ready is not null)
        {
            Log.Write("O Codex repetiu o pedido. Resposta pronta reaproveitada.");
            return ready;
        }
        if (joined)
            Log.Write("O Codex repetiu o pedido. Acompanhando a execução em andamento.");

        try
        {
            var answer = await entry.Run.WaitAsync(ct).ConfigureAwait(false);
            lock (_gate) entry.Subscribers.Remove(me);
            return answer;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            string? partial;
            lock (_gate)
            {
                entry.Subscribers.Remove(me);
                partial = entry.LastText;
                // A entrada fica até o processo terminar, inclusive depois que o último cliente sai.
                if (entry.Subscribers.Count == 0 && entry.Result is null)
                    _ = entry.Cts.CancelAsync();
            }
            return new(partial ?? "", "Interrompido");
        }
    }

    private void Fan(Entry entry, string? text = null, string? status = null)
    {
        List<Subscriber> subscribers;
        lock (_gate)
        {
            if (status is not null) entry.Statuses.Add(status);
            if (text is not null) entry.LastText = text;
            subscribers = [.. entry.Subscribers];
        }
        foreach (var s in subscribers)
        {
            if (status is not null) s.OnStatus(status);
            if (text is not null) s.OnText(text);
        }
    }

    private Answer Settle(string key, Entry entry, Answer answer)
    {
        lock (_gate)
        {
            if (answer.Error is null)
            {
                entry.Result = answer;
                entry.FinishedAt = Clock();
            }
            else
            {
                _entries.Remove(key);
                if (entry.Submitted)
                {
                    _uncertain.Add(key);
                    answer = answer with { Error = answer.Error + " " + Uncertain };
                }
            }
            return answer;
        }
    }
}

using System.Diagnostics;
using WinStatusBar.Core.Ai;
using WinStatusBar.Services;
using T = WinStatusBar.Core.Ai.AgentPrompt.Target;

namespace WinStatusBar.Views;

public sealed partial class BarWindow
{
    // Tempos da escolha automática. As listas de modelos têm prazo próprio, para não gastar o tempo das tentativas.
    private static readonly TimeSpan RouteCatalogWait = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan RouteAttemptWait = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan RouteAttemptsWait = TimeSpan.FromSeconds(30);
    /// <summary>Por quanto tempo a lista de modelos de uma conta vale para a escolha, sem consultar de novo a cada conversa.</summary>
    private static readonly TimeSpan RouteCatalogTtl = TimeSpan.FromMinutes(5);
    private readonly Dictionary<T, DateTime> _routeCatalogAt = new();

    private string AutoChoiceNote(T target, string? model, string? effort, string reason)
        => "Escolhido automaticamente: " + DestinationName(AgentPrompt.Key(target)) + " · " + ModelLabel(target, model)
           + " · " + (effort is null ? "padrão" : AgentPrompt.EffortLabel(effort)) + " — " + reason;

    /// <summary>
    /// Lista de modelos para a escolha. Contas e APIs reaproveitam a lista guardada por alguns minutos; IA local, Qira e
    /// Copilot são lidos sempre, porque a leitura é local e a disponibilidade deles muda (servidor parado, app fechado).
    /// Null quando a lista não chegou no prazo: o destino fica fora desta escolha.
    /// </summary>
    private async Task<AgentPrompt.Catalog?> RouteCatalogAsync(T t, CancellationToken ct)
    {
        CheckCatalogProfile();
        bool fresh = t is not (T.Local or T.Qira or T.Copilot or T.DeepSeekChat)
                     && _routeCatalogAt.TryGetValue(t, out var at) && DateTime.UtcNow - at < RouteCatalogTtl
                     && _catalogs.TryGetValue(t, out var cached) && cached.Error is null;
        try
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(RouteCatalogWait);
            var catalog = await CatalogFor(t, reload: !fresh, ct: wait.Token);
            wait.Token.ThrowIfCancellationRequested();
            if (!fresh && catalog.Error is null) _routeCatalogAt[t] = DateTime.UtcNow;
            return catalog;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    private bool RouteBlocked(T target)
    {
        var now = DateTimeOffset.Now;
        return target switch
        {
            T.Codex => _hub.Codex.Quota?.IsBlocked(now) == true,
            T.Claude => _hub.Claude.Quota?.IsBlocked(now) == true,
            T.Qira => QiraBridge.CurrentQuota is { Unlimited: false, Limit: > 0 } q && q.Used >= q.Limit
                && (q.Renews is null || q.Renews > now),
            _ => false,
        };
    }

    private string RouteBlockedNote(T target) => Localization.F("{0} está com a cota esgotada. Escolha outro destino ou inicie uma nova conversa.",
        new object?[] { DestinationName(AgentPrompt.Key(target)) });

    /// <summary>Situação de cada destino agora (cota usada, tipo de conta), para o auxiliar pesar custo e disponibilidade.</summary>
    private Dictionary<T, string> RouteNotes()
    {
        var notes = new Dictionary<T, string>();
        var now = DateTimeOffset.Now;
        void Plan(T t, QuotaSnapshot? quota)
        {
            if (quota is null) return;
            if (quota.IsBlocked(now)) { notes[t] = "cota esgotada agora; não escolha"; return; }
            var parts = new List<string>();
            if (quota.Primary is { } p && !p.IsExpired(now)) parts.Add($"cota de 5 h: {Math.Round(p.UsedPercent)}% usada");
            if (quota.Secondary is { } s && !s.IsExpired(now)) parts.Add($"cota de 7 dias: {Math.Round(s.UsedPercent)}% usada");
            if (parts.Count > 0) notes[t] = string.Join("; ", parts);
        }
        Plan(T.Codex, _hub.Codex.Quota);
        Plan(T.Claude, _hub.Claude.Quota);
        notes[T.Gemini] = _settings.Current.GeminiAuth == "api" ? "chave de API do Google (cobrança por uso)" : "conta Google (sem custo por pedido)";
        if (QiraBridge.CurrentQuota is { Unlimited: false } credits) notes[T.Qira] = $"créditos Qira: {Math.Round(credits.PercentRemaining)}% restantes";
        return notes;
    }

    private async Task<AutoDestinationRouter.Choice> ChooseDestinationAsync(string prompt, CancellationToken ct, AutoDestinationRouter.RequestInfo info)
    {
        var clock = Stopwatch.StartNew();
        var profile = CurrentProfile();
        bool consult = _settings.Current.CommandAutoAssistants;
        var assistants = new List<string>();
        void Validate()
        {
            ct.ThrowIfCancellationRequested();
            if (_closing || DestinationKey() != "auto" || profile != CurrentProfile()) throw new OperationCanceledException(ct);
        }
        AutoDestinationRouter.Choice Describe(AutoDestinationRouter.Choice choice) => assistants.Count == 0 ? choice
            : choice with { Reason = choice.Reason + " · Auxiliares consultados: " + string.Join(", ", assistants) };
        T defaultTarget = DefaultTarget();
        var preferred = Enum.GetValues<T>().ToDictionary(t => t, Preferred);
        var fallback = new AutoDestinationRouter.Choice(defaultTarget, null, null, consult
            ? "destino padrão; seleção automática indisponível" : "escolha por disponibilidade, sem auxiliares", CanRun: false);
        var catalogs = new Dictionary<T, AgentPrompt.Catalog>();
        string how = "destino padrão";
        try
        {
            Validate();
            // Contas, APIs e o Qira (se instalado e ligado) são lidos juntos; uma lista lenta não derruba as outras.
            bool qira = QiraAppBridge.IsInstalled && _settings.Current.QiraEnabled;
            var results = await Task.WhenAll(Enum.GetValues<T>().Where(t => t != T.Local && (t != T.Qira || qira) && !RouteBlocked(t))
                .Select(async t => (Target: t, Catalog: await RouteCatalogAsync(t, ct))));
            Validate();
            foreach (var item in results) if (item.Catalog is not null) catalogs[item.Target] = item.Catalog;
            catalogs = AutoDestinationRouter.Executable(catalogs, RouteBlocked);
            // IA local: só é consultada quando não há conta nem API (último recurso), para não atrasar o caso comum.
            if (_settings.Current.LocalEnabled && !catalogs.Any(x => AutoDestinationRouter.Eligible(x.Key, x.Value))
                && await RouteCatalogAsync(T.Local, ct) is { } local) catalogs[T.Local] = local;
            Validate();

            // Keep DefaultTarget+Effective as the normal fallback. If that destination does not exist
            // on this PC, use a concrete available one instead of sending to an absent CLI.
            string? reason = null;
            if (!catalogs.TryGetValue(defaultTarget, out var defaultCatalog) || !AutoDestinationRouter.Eligible(defaultTarget, defaultCatalog))
            {
                if (AutoDestinationRouter.Routers(catalogs).FirstOrDefault() is { } available) defaultTarget = available.Target;
                else if (catalogs.FirstOrDefault(x => AutoDestinationRouter.Eligible(x.Key, x.Value)) is { Value: not null } other) defaultTarget = other.Key;
                else if (AutoDestinationRouter.LastResort(catalogs) is { } last) { defaultTarget = last; reason = AutoDestinationRouter.LastResortReason(last); how = "último recurso"; }
            }
            var effective = Effective(defaultTarget, catalogs.GetValueOrDefault(defaultTarget), preferred[defaultTarget]);
            fallback = fallback with { Target = defaultTarget, Model = effective.Model, Effort = effective.Effort, Reason = reason ?? fallback.Reason,
                CanRun = catalogs.TryGetValue(defaultTarget, out var concrete) && AutoDestinationRouter.Available(concrete) };

            if (!consult || !_settings.Current.CommandAutoAssistants || !fallback.CanRun) return fallback;
            using var attempts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempts.CancelAfter(RouteAttemptsWait);
            string request = AutoDestinationRouter.Prompt(prompt, catalogs, RouteNotes(), info);
            foreach (var auxiliary in AutoDestinationRouter.Routers(catalogs))
            {
                Validate();
                if (attempts.IsCancellationRequested || !_settings.Current.CommandAutoAssistants) break;
                T router = auxiliary.Target;
                if (RouteBlocked(router)) continue;
                var api = router == T.Api ? ApiConfig() : null;
                string name = DestinationName(AgentPrompt.Key(router));
                assistants.Add(name);
                SetNote("Escolha por mim · consultando " + name + " sobre a pergunta, sem contexto da janela nem arquivos.");
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(attempts.Token);
                attempt.CancelAfter(RouteAttemptWait);
                AgentPrompt.Result result;
                try
                {
                    var token = attempt.Token;
                    result = await Task.Run(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (profile != CurrentProfile() || RouteBlocked(router) || !_settings.Current.CommandAutoAssistants)
                            throw new OperationCanceledException(token);
                        return AgentPrompt.RunAsync(router, request, auxiliary.Model, auxiliary.Effort, api,
                            AgentPrompt.Options.None with { Ephemeral = true }, _ => { }, token);
                    }, token).WaitAsync(token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { continue; }
                Validate();
                if (result.Error is not null) continue;
                // Resposta que não serve (destino inventado, JSON quebrado): tenta o próximo auxiliar antes do destino padrão.
                if (AutoDestinationRouter.Parse(result.Text, catalogs) is not { } choice || RouteBlocked(choice.Target)) continue;
                App.Log($"Escolha por mim: {AgentPrompt.Key(choice.Target)} · auxiliar {AgentPrompt.Key(router)} · {clock.ElapsedMilliseconds} ms");
                return Describe(choice);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (Exception ex) when (!ct.IsCancellationRequested) { App.Log("Roteador automático: " + ex.Message); }
        Validate();
        App.Log($"Escolha por mim: {AgentPrompt.Key(fallback.Target)} · {how} · {clock.ElapsedMilliseconds} ms");
        return Describe(fallback with { CanRun = fallback.CanRun && !RouteBlocked(fallback.Target) });
    }
}

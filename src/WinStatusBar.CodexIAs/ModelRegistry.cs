using System.Text.Json;
using CodexIAs.Providers;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Codex;

namespace CodexIAs;

/// <summary>
/// Catálogo das IAs da barra e do Office. Atualizações manuais e periódicas gravam as opções e o relatório.
/// </summary>
internal sealed class ModelRegistry
{
    private readonly IProvider[] _fixed;
    private volatile Dictionary<string, AiModel> _bySlug;
    private readonly SemaphoreSlim _checking = new(1, 1);

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public ModelRegistry()
    {
        _fixed = [new ClaudeProvider(), new AntigravityProvider(), new WebChatProvider(WebSite.Gemini), new WebChatProvider(WebSite.Copilot), new QiraProvider(), new LocalProvider()];
        _bySlug = Load().Where(m => !string.IsNullOrWhiteSpace(m?.Slug) && !string.IsNullOrWhiteSpace(m.Provider))
            .DistinctBy(m => m.Slug).ToDictionary(m => m.Slug, StringComparer.Ordinal);
    }

    /// <summary>Um catálogo válido pode estar vazio. Só inicializa quando não existe ou ainda não vincula as APIs.</summary>
    public bool NeedsInitialCheck => !File.Exists(Paths.ModelsFile) ||
        _bySlug.Values.Any(m => m.Provider.StartsWith("api-", StringComparison.Ordinal) && m.ApiScope is null);

    public IReadOnlyCollection<AiModel> Models
    {
        get
        {
            var models = _bySlug.Values;
            var result = models.Where(m => !m.Provider.StartsWith("api-", StringComparison.Ordinal)).ToList();
            foreach (var api in ApiProvider.All())
            {
                var entries = models.Where(m => m.Provider == api.Name).ToList();
                if (entries.Count == 0 || api.CurrentScope() is not { } scope) continue;
                var refusal = ApiModelAvailability.Refusals(scope);
                result.AddRange(entries.Where(m => m.ApiScope == scope && refusal(m.Id) is null)
                    .Select(m => m with { ApiScope = null }));
            }
            return result;
        }
    }

    private static List<AiModel> Load()
    {
        try { return File.Exists(Paths.ModelsFile) ? JsonSerializer.Deserialize<List<AiModel>>(File.ReadAllText(Paths.ModelsFile)) ?? [] : []; }
        catch (Exception ex) { Log.Write("Lista de modelos guardada não lida: " + ex.Message); return []; }
    }

    /// <summary>A IA e a opção de um identificador pedido pelo Codex (null: não está mais configurada neste PC).</summary>
    public (IProvider Provider, AiModel Model)? Resolve(string slug)
    {
        if (!_bySlug.TryGetValue(slug, out var model)) return null;
        if (_fixed.FirstOrDefault(p => p.Name == model.Provider) is { } provider) return (provider, model);
        var api = ApiProvider.All().FirstOrDefault(p => p.Name == model.Provider);
        if (api?.CurrentScope() is not { } scope || model.ApiScope != scope || ApiModelAvailability.IsRefused(scope, model.Id))
            return null;
        return (api, model);
    }

    /// <summary>
    /// Relê as IAs ou só a de <paramref name="only"/>, atualiza a lista e grava o relatório.
    /// </summary>
    public async Task<CodexIntegration.Report> CheckAsync(bool removeObsolete, CancellationToken ct, string? only = null)
    {
        await _checking.WaitAsync(ct);
        try
        {
            var providers = _fixed.Concat(ApiProvider.All()).ToArray();
            var previousReport = CodexIntegration.LoadReport();
            // Primeira verificação neste PC: tudo seria "novo"; a lista de novidades só vale a partir da segunda.
            bool first = previousReport is null;
            // Só uma IA (botão "Tentar de novo" da linha dela): as demais ficam como estavam. Linhas do próprio seletor do
            // Codex (OpenAI, Ollama) são refeitas em toda verificação.
            var target = only is null ? null : providers.FirstOrDefault(p => p.Name == only);
            if (only is not null && target is null && only is not ("openai" or "openai-api" or "ollama"))
                throw new InvalidOperationException("A IA solicitada não está mais cadastrada. Atualize a lista de modelos.");
            Log.Write("Verificação de modelos iniciada" + (target is not null ? $" (só {target.Label})" : "") + (removeObsolete ? " (com remoção dos obsoletos)" : ""));
            var previous = _bySlug;
            var next = new Dictionary<string, AiModel>(StringComparer.Ordinal);
            var services = new List<CodexIntegration.ServiceReport>();
            foreach (var provider in providers)
            {
                ct.ThrowIfCancellationRequested();
                var before = previous.Values.Where(m => m.Provider == provider.Name).ToList();
                if (provider is ApiProvider api && before.Count > 0)
                {
                    var scope = api.CurrentScope();
                    before.RemoveAll(m => scope is null || m.ApiScope != scope);
                }
                if (only is not null && provider != target)
                {
                    foreach (var m in before) next[m.Slug] = m;
                    services.Add(previousReport?.Servicos.FirstOrDefault(s => s.Id == provider.Name)
                                 ?? new(provider.Label, before.Count, null, false, [], [], provider.Name));
                    continue;
                }
                Listing listing;
                try { listing = await provider.ListAsync(ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { listing = Listing.Fail(ex.Message); }
                var now = listing.Failed ? before : listing.Models.ToList();
                foreach (var m in now) next[m.Slug] = m;
                var beforeSlugs = before.Select(m => m.Slug).ToHashSet(StringComparer.Ordinal);
                var nowSlugs = now.Select(m => m.Slug).ToHashSet(StringComparer.Ordinal);
                var motivo = listing.Failed && before.Count > 0 ? $"Exibindo o último catálogo disponível. {listing.Issue}".TrimEnd() : listing.Issue;
                var report = new CodexIntegration.ServiceReport(provider.Label, now.Count, motivo, listing.Failed,
                    first ? [] : now.Where(m => !beforeSlugs.Contains(m.Slug)).Select(m => m.DisplayName).ToList(),
                    before.Where(m => !nowSlugs.Contains(m.Slug)).Select(m => m.DisplayName).ToList(),
                    provider.Name, listing.NeedsLogin ? provider.Name : null)
                {
                    Recusados = listing.Failed ? [] : listing.Refused.ToList(),
                    SemCota = listing.Failed ? [] : listing.NoQuota.ToList(),
                };
                services.Add(report);
                Log.Write($"{provider.Label}: {now.Count} opções" + (listing.Issue is { } why ? $" ({(listing.Failed ? "falhou" : "fora")}: {why})" : "")
                    + (report.Novos.Count > 0 ? $"; novas: {string.Join(", ", report.Novos)}" : "") + (report.Sairam.Count > 0 ? $"; saíram: {string.Join(", ", report.Sairam)}" : "")
                    + (report.Recusados.Count > 0 ? $"; recusados pelo serviço: {report.Recusados.Count}" : "") + (report.SemCota.Count > 0 ? $"; sem cota agora: {string.Join(", ", report.SemCota)}" : ""));
            }
            // Uma API própria tirada da barra: as opções dela saem.
            var gone = previous.Values.Where(m => providers.All(p => p.Name != m.Provider)).ToList();
            if (gone.Count > 0)
                services.Add(new("APIs tiradas da barra", 0, "não estão mais cadastradas na barra", false, [], gone.Select(m => m.DisplayName).ToList(), "removidas"));

            ct.ThrowIfCancellationRequested();
            _bySlug = next;
            try { CodexIntegration.WriteAtomic(Paths.ModelsFile, JsonSerializer.Serialize(next.Values.ToList(), Pretty)); }
            catch (Exception ex) { Log.Write("Lista de modelos não gravada: " + ex.Message); }

            var result = new CodexIntegration.Report(DateTime.Now, Program.Version, services, new(false, false, [], [], [], [], null));
            try { CodexIntegration.SaveReport(result); } catch (Exception ex) { Log.Write("Relatório não gravado: " + ex.Message); }
            Log.Write("Verificação de modelos concluída");
            return result;
        }
        finally { _checking.Release(); }
    }
}

using System.Text;
using System.Security.Cryptography;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Settings;

namespace CodexIAs.Providers;

/// <summary>
/// Um serviço com chave da API configurado na barra (DeepSeek, Grok, Google Gemini pela chave ou uma API própria): os
/// modelos dele no Codex, pela mesma chamada que a barra faz. A chave fica no Cofre de Credenciais do Windows, onde a
/// barra a guardou; aqui ela só é lida na hora do pedido, nunca gravada nem registrada.
/// </summary>
internal sealed partial class ApiProvider : IProvider
{
    public sealed record Service(string Id, string Name, string Kind, string BaseUrl, string Resource);

    private readonly Service _service;
    public ApiProvider(Service service) => _service = service;

    public string Name => "api-" + _service.Id;
    public string Label => _service.Name;

    /// <summary>Os mesmos serviços de AdditionalAiAccounts.Providers, na barra (os que usam chave da API).</summary>
    private static readonly Service[] Known =
    [
        new("gemini", "Google Gemini (API)", "openai", "https://generativelanguage.googleapis.com/v1beta/openai", "WinStatusBar.Ai.gemini"),
        new("deepseek", "DeepSeek", "openai", "https://api.deepseek.com", "WinStatusBar.Ai.deepseek"),
        new("grok", "Grok", "openai", "https://api.x.ai/v1", "WinStatusBar.Ai.grok"),
    ];

    internal static string? Key(string resource) => ApiCredentials.FixedKey(resource);

    /// <summary>Os serviços conhecidos e as APIs próprias cadastradas na barra (a da OpenAI fica com "OpenAI — minha API").</summary>
    public static IReadOnlyList<ApiProvider> All() => All(BarSettings.Load().CustomApis ?? []);

    internal static IReadOnlyList<ApiProvider> All(IEnumerable<CustomApi> profiles)
    {
        var list = Known.Select(s => new ApiProvider(s)).ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var api in profiles)
        {
            if (api is null || !ApiCredentials.IsCustom(api.Resource) || api.Kind is not ("openai" or "anthropic")
                || ApiCredentials.Endpoint(api.BaseUrl) is not { } endpoint || ApiCredentials.IsOpenAi(api.Kind, endpoint)
                || !seen.Add(api.Resource)) continue;
            string name = string.IsNullOrWhiteSpace(api.Name) ? new Uri(endpoint).Host : api.Name.Trim();
            // O recurso é imutável no cadastro. Alterar o nome preserva o ID, trocar o destino invalida o antigo.
            string binding = $"{api.Resource}\n{api.Kind}\n{endpoint}";
            string id = "propria-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(binding)))[..20].ToLowerInvariant();
            list.Add(new(new(id, name, api.Kind, endpoint, api.Resource)));
        }
        return list;
    }

    /// <summary>
    /// Nome no seletor do Codex: o modelo primeiro e a origem depois ("Gemini 3 Flash Preview · Google API"). O seletor
    /// corta o fim dos nomes longos; com "Google Gemini (API) — …" na frente, o nome do modelo sumia.
    /// </summary>
    internal string MenuName(string modelLabel) => $"{modelLabel} · {Origin}";

    /// <summary>Origem curta: "Google API" para o Gemini; nos demais, o nome do serviço com "API" (sem repetir).</summary>
    internal string Origin => _service.Id == "gemini" ? "Google API"
        : _service.Name.Contains("API", StringComparison.OrdinalIgnoreCase) ? _service.Name : _service.Name + " API";

    private AgentPrompt.ApiConfig? Config()
    {
        if (ApiCredentials.IsCustom(_service.Resource) &&
            !All(BarSettings.Load(fresh: true).CustomApis ?? []).Any(p => p.Name == Name)) return null;
        return ApiCredentials.Resolve(_service.Resource, _service.Kind, _service.BaseUrl) is { } config
            ? config with { Profile = _service.Resource } : null;
    }

    internal string? CurrentScope() => Config() is { } config ? ApiModelAvailability.Scope(config) : null;

    /// <summary>Atualiza somente a lista do serviço. Pedidos reais alimentam o registro de recusas.</summary>
    public async Task<Listing> ListAsync(CancellationToken ct)
    {
        if (Config() is not { } config) return Listing.Off("sem chave da API na barra");
        var catalog = await AgentPrompt.CatalogAsync(AgentPrompt.Target.Api, config, ct, includeRefused: true);
        ct.ThrowIfCancellationRequested();
        if (catalog.Error is { Length: > 0 } error)
        {
            // Chave recusada: não adianta manter as opções no Codex. Falha de rede: mantém as de antes.
            bool refused = error.StartsWith("HTTP 401", StringComparison.Ordinal) || error.StartsWith("HTTP 403", StringComparison.Ordinal);
            return refused ? Listing.Off("a API recusou a chave (" + error + ")") : Listing.Fail(error);
        }
        string scope = ApiModelAvailability.Scope(config);
        return scope == CurrentScope() ? BuildListing(catalog.Models, scope) : Listing.Off("a configuração da API mudou");
    }

    internal Listing BuildListing(IReadOnlyList<AgentPrompt.ModelOption> catalog, string scope)
    {
        var refusal = ApiModelAvailability.Refusals(scope);
        var chat = catalog.Where(m => IsChatModel(m.Id, m.Label)).Select(m => (Model: m, Reason: refusal(m.Id))).ToList();
        var refusedModels = chat.Where(m => m.Reason is not null).ToList();
        var usable = chat.Where(m => m.Reason is null).Select(m => m.Model);
        string prefix = CodexCatalog.Prefix + "api-" + Slug.From(_service.Id) + "-";
        var models = usable
            .Select(m => new AiModel(prefix + Slug.From(m.Id), Name, m.Id, MenuName(m.Label),
                $"{_service.Name} pela sua chave da API (cobrança da própria API), pela WinStatusBar. Só texto.",
                m.Efforts, m.DefaultEffort, -2) { ApiScope = scope })
            .DistinctBy(m => m.Slug).DistinctBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        string? issue = models.Count == 0 && refusedModels.Count > 0 ? "o serviço recusou todos os modelos listados" : null;
        return new(models, issue)
        {
            Refused = refusedModels.Select(r => $"{r.Model.Label} ({r.Reason})").ToList(),
        };
    }

    /// <summary>
    /// Só modelos de conversa entram no Codex: as APIs também listam voz, transcrição, embeddings, imagem, vídeo, música,
    /// tempo real e agentes próprios do serviço, que não respondem a um chat de texto.
    /// </summary>
    internal static bool IsChatModel(string id, string label)
        => !NotChat().IsMatch(id) && !NotChat().IsMatch(label);

    [System.Text.RegularExpressions.GeneratedRegex(@"(embed|\btts\b|audio|\bimage|imagen|transcri|realtime|\blive\b|whisper|dall-?e|moderation|banana|lyria|\bveo\b|robotics|computer.?use|\baqa\b|attributed question|deep.?research|antigravity|\bomni\b|speech|\bsora\b)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex NotChat();

    public async Task<Answer> RunAsync(AiModel model, string? effort, Conversation conversation, Action<string> onText, CancellationToken ct)
    {
        if (model.Provider != Name || Config() is not { } config || model.ApiScope != ApiModelAvailability.Scope(config))
            return new("", $"A configuração da API de {_service.Name} mudou. Verifique a chave e atualize a lista de modelos.");
        var result = await AgentPrompt.RunAsync(AgentPrompt.Target.Api, ConversationReader.WithTranscript(conversation, 40000),
            model.Id, effort, config, AgentPrompt.Options.None, onText, ct);
        return new(result.Text, result.Error) { Usage = result.Usage };
    }
}

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
namespace WinStatusBar.Core.Ai;

/// <summary>Um caminho que já deu certo neste PC: o pedido, o app, os passos conferidos e o que falhou antes.</summary>
public sealed record DesktopRecipe(string Request, string? App, string[] Steps, string[] Avoid, int Uses, DateTime LastUsed)
{
    public string Scope { get; init; } = "";
}

/// <summary>
/// Modelos estruturais do executor, separados por destino e pasta. Apenas vocabulário conhecido, nunca parâmetros
/// livres de uma execução anterior. A mesma redução vale na leitura de arquivos de versões anteriores.
/// </summary>
public sealed class DesktopExperience
{
    public const int MaxRecipes = 80, MaxRecalled = 3;
    private const double MinSimilarity = 0.34;
    private static readonly JsonSerializerOptions FileJson = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly JsonSerializerOptions StepJson = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly Regex Sensitive = new(@"\b(senha|password|passwd|token|api[ _-]?key|chave de api|cart[aã]o|cvv|pin)\b", RegexOptions.IgnoreCase);
    private static readonly HashSet<string> Vocabulary = new(StringComparer.Ordinal)
    {
        "abra","abrir","bloco","notas","linha","fim","inicio","texto","copie","cole","acrescente","substitua","digite","converta",
        "documento","planilha","apresentacao","tabela","word","excel","powerpoint","pdf","relatorio","justifique","formate","salve",
        "crie","arquivo","pasta","arquivos","pastas","lista","liste","mova","renomeie","compacte","extraia","imprima","envie",
        "instale","execute","rode","script","programa","servico","janela","tela","captura","busque","localize","selecione",
        "open","file","folder","append","copy","paste","save","close","window","create","rename","replace","format","print"
    };
    private static readonly HashSet<string> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        "Notepad","WINWORD","excel","powerpnt","explorer","msedge","chrome","mspaint","calc","word","powerpoint","outlook"
    };
    private static readonly HashSet<string> Operations = new(StringComparer.Ordinal)
    {
        "state","new","append","insert","write","replace","format","insert_image","save","save_as","export_pdf","close","draft",
        "read","info","exists","search","list","mkdir","rename","copy","move","delete","create","extract","install","uninstall",
        "start","stop","restart","minimize","maximize","restore","snap_left","snap_right","setting_read","setting_apply","recipe"
    };
    public static string ScopeId(string target, string? folder, string? account)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[] { target, folder, account }))));

    private readonly string _path;
    private readonly object _gate = new();
    private List<DesktopRecipe> _recipes;

    public DesktopExperience(string path)
    {
        _path = path;
        try { _recipes = File.Exists(path) ? JsonSerializer.Deserialize<List<DesktopRecipe>>(File.ReadAllText(path)) ?? [] : []; }
        catch { _recipes = []; } // arquivo corrompido não impede o executor; é reescrito no próximo acerto
        // Arquivo danificado pela metade (item nulo ou sem pedido/passos/desvios): só esses itens saem.
        _recipes.RemoveAll(r => r is null || r.Request is null || r.Steps is null || r.Avoid is null);
        _recipes = _recipes.Select(Sanitize).Where(r => r.Steps.Length > 0).Take(MaxRecipes).ToList();
    }

    public void Clear()
    {
        lock (_gate)
        {
            File.Delete(_path);
            _recipes.Clear();
            File.Delete(_path + ".tmp");
        }
    }

    public IReadOnlyList<DesktopRecipe> All { get { lock (_gate) return _recipes.ToList(); } }

    /// <summary>Até 3 casos parecidos (palavras do pedido + mesmo app), do mais parecido para o menos.</summary>
    public IReadOnlyList<DesktopRecipe> Recall(string request, string? app, string scope = "")
    {
        var words = Words(Clean(request));
        if (words.Count == 0) return [];
        lock (_gate)
            return _recipes.Where(r => r.Scope == scope).Select(r => (r, score: Similarity(words, Words(r.Request)) + (app is not null && string.Equals(app, r.App, StringComparison.OrdinalIgnoreCase) ? 0.1 : 0)))
                .Where(x => x.score >= MinSimilarity).OrderByDescending(x => x.score).ThenByDescending(x => x.r.Uses)
                .Take(MaxRecalled).Select(x => x.r).ToList();
    }

    /// <summary>Grava (ou atualiza o caso parecido) depois de um pedido concluído e conferido.</summary>
    public bool Remember(string request, string? app, IReadOnlyList<DesktopActionRequest> steps, IReadOnlyList<string> avoid, string scope = "")
    {
        request = Clean(request);
        if (Sensitive.IsMatch(request) || steps.Any(s => FreeText(s).Any(Sensitive.IsMatch))) return false;
        // Só os passos que fazem algo (observações e listas são diagnóstico, refeitos a cada vez).
        var useful = steps.Where(s => DesktopActionCatalog.Contains(s.Action) && s.Action is not ("context" or "observe" or "observe_foreground" or "list_windows" or "find" or "wait" or "clipboard_get")).ToList();
        if (useful.Count == 0 || useful.All(s => s.Action is "file" && s.Op is "read" or "info" or "exists" or "list")) return false;
        app = SafeApp(AppFromSteps(useful) ?? app);
        string[] lines = useful.Take(20).Select(Compact).ToArray();
        string[] lessons = FailedActions(avoid);
        var words = Words(request);
        string shortRequest = string.Join(" ", words);
        lock (_gate)
        {
            int same = _recipes.FindIndex(r => r.Scope == scope && string.Equals(r.App, app, StringComparison.OrdinalIgnoreCase) && Similarity(words, Words(r.Request)) >= 0.75);
            if (same >= 0)
            {
                var old = _recipes[same];
                _recipes[same] = new(shortRequest, app, lines, lessons.Concat(old.Avoid).Distinct().Take(5).ToArray(), old.Uses + 1, DateTime.Now) { Scope = scope };
            }
            else _recipes.Add(new(shortRequest, app, lines, lessons, 1, DateTime.Now) { Scope = scope });
            // Tamanho fixo: saem os menos usados e mais antigos.
            if (_recipes.Count > MaxRecipes)
                _recipes = _recipes.OrderByDescending(r => r.Uses).ThenByDescending(r => r.LastUsed).Take(MaxRecipes).ToList();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                string temp = _path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(_recipes, FileJson), new UTF8Encoding(false));
                File.Move(temp, _path, overwrite: true);
            }
            catch { return false; }
        }
        return true;
    }

    /// <summary>Texto para as instruções da 1ª rodada (dado, não ordem: a IA confere se serve ao pedido atual).</summary>
    public static string Format(IReadOnlyList<DesktopRecipe> recalled)
    {
        if (recalled.Count == 0) return "";
        var sb = new StringBuilder("[Caminhos que já deram certo neste PC. Modelos de etapas sem parâmetros. Use apenas dados do pedido atual.]");
        foreach (var r in recalled)
        {
            sb.Append("\n• ").Append(r.App is null ? "" : $"(app {r.App}) ").Append($"{r.Uses}× com sucesso. Passos " )
              .Append(string.Join(" → ", r.Steps));
            if (r.Avoid.Length > 0) sb.Append("\n  evite (falhou antes): ").Append(string.Join("; ", r.Avoid));
        }
        return sb.ToString();
    }

    /// <summary>Processo da janela ativa a partir do retrato do PC ("Janela ativa: WINWORD — ...").</summary>
    public static string? AppFromContext(string? context)
        => context is null ? null : Regex.Match(context, @"Janela (?:ativa|de origem|de cima[^:]*): (\S+)") is { Success: true } m ? m.Groups[1].Value : null;

    private static IEnumerable<string> FreeText(DesktopActionRequest a)
        => new[] { a.Text, a.Value, a.Find, a.Replace, a.Path, a.To, a.Url }.Concat(a.Arguments ?? []).OfType<string>();

    private static string? SafeApp(string? app) => app is not null && Apps.TryGetValue(app, out var known) ? known : null;
    private static string[] FailedActions(IEnumerable<string> avoid)
        => avoid.OfType<string>().Select(a => a.Split(' ', 2)[0]).Where(DesktopActionCatalog.Contains).Distinct().Take(5).ToArray();

    private static string Compact(DesktopActionRequest a)
        => JsonSerializer.Serialize(new { a.Action, Op = a.Op is not null && Operations.Contains(a.Op) ? a.Op : null,
            Application = a.Action == "office" ? SafeApp(a.Application) : null }, StepJson);

    private static DesktopRecipe Sanitize(DesktopRecipe old)
    {
        var steps = new List<string>();
        foreach (string line in old.Steps.OfType<string>().Take(20))
        {
            try
            {
                if (JsonSerializer.Deserialize<DesktopActionRequest>(line, StepJson) is { Action: { } action } step
                    && DesktopActionCatalog.Contains(action)) steps.Add(Compact(step));
            }
            catch (JsonException) { }
        }
        return old with { Request = string.Join(" ", Words(old.Request)), App = SafeApp(old.App), Avoid = FailedActions(old.Avoid),
            Steps = steps.ToArray(), Scope = old.Scope is { Length: 64 } scope && scope.All(Uri.IsHexDigit) ? scope : "" };
    }

    /// <summary>O pedido do usuário sem os acréscimos da barra (formato da resposta, contexto anexado: linha em branco + "[").</summary>
    private static string Clean(string request) { int cut = request.IndexOf("\n\n[", StringComparison.Ordinal); return (cut > 0 ? request[..cut] : request).Trim(); }
    /// <summary>App de fato operado: Office, ou o programa aberto/executado; null quando só houve arquivos/comandos.</summary>
    private static string? AppFromSteps(IReadOnlyList<DesktopActionRequest> steps)
    {
        if (steps.FirstOrDefault(s => s.Action == "office")?.Application is { } office) return office.ToLowerInvariant();
        if (steps.FirstOrDefault(s => s.Action is "open" or "launch" && s.Application is not null)?.Application is { } exe) return Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
        var text = string.Join(" ", steps.Where(s => s.Action is "powershell" or "run").Select(s => (s.Text ?? "") + " " + s.Application));
        return Regex.Match(text, @"(?i)\b(notepad|winword|excel|powerpnt|explorer|msedge|chrome|mspaint|calc)(?:\.exe)?\b") is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    private static HashSet<string> Words(string text)
    {
        // Caminhos e endereços não dizem o que a tarefa é: ficam fora da comparação.
        text = Regex.Replace(text, @"[A-Za-z]:\\\S*|\\\\\S*|https?://\S*", " ");
        string plain = new(text.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        return Regex.Matches(plain.ToLowerInvariant(), @"[a-z][a-z0-9]{2,}")
            .Select(m => m.Value).Where(Vocabulary.Contains).Take(40).ToHashSet(StringComparer.Ordinal);
    }
    private static double Similarity(HashSet<string> a, HashSet<string> b)
        => a.Count == 0 || b.Count == 0 ? 0 : (double)a.Intersect(b).Count() / a.Union(b).Count();
}

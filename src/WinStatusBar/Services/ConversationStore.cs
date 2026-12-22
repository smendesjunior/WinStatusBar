using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;

namespace WinStatusBar.Services;

/// <summary>Uma conversa da barra de comando, de qualquer IA (Claude Code, Codex, IA local ou API).</summary>
internal sealed class SavedConversation
{
    [JsonRequired] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [JsonRequired] public string Title { get; set; } = string.Empty;
    /// <summary>Contexto resumido para o histórico (assuntos perguntados e o começo da última resposta).</summary>
    public string Summary { get; set; } = string.Empty;
    /// <summary>Resumo escrito pela IA local, quando houve (senão null).</summary>
    public string? AiSummary { get; set; }
    [JsonRequired] public string Target { get; set; } = string.Empty;   // "claude", "codex", "local", "api"
    public string? ApiEndpoint { get; set; }
    public string? Model { get; set; }
    public string? Effort { get; set; }
    public string? AutoReason { get; set; }
    public string? Session { get; set; }                 // sessão do CLI (Claude/Codex) para continuar
    public bool ImportedToApp { get; set; }
    public string? ProjectName { get; set; }
    public List<string> ProjectPaths { get; set; } = new();
    /// <summary>Pasta de trabalho da conversa (o Claude só retoma a sessão na mesma pasta).</summary>
    public string? WorkDir { get; set; }
    [JsonRequired] public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    [JsonRequired] public DateTimeOffset Updated { get; set; } = DateTimeOffset.Now;
    [JsonRequired] public List<SavedMessage> Messages { get; set; } = new();
    internal ConversationStore.Removal? VersionOnDisk { get; set; }
}

internal sealed class SavedMessage
{
    [JsonRequired] public string Role { get; set; } = "user";
    [JsonRequired] public string Content { get; set; } = string.Empty;
    /// <summary>
    /// Só nas perguntas: IA, modelo e nível usados nesse envio (a conversa pode trocar de IA no meio, como no Codex).
    /// Conversas antigas não têm; valem os dados da conversa.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Agent { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Effort { get; set; }
}

/// <summary>
/// Histórico universal das conversas da barra de comando:
/// um arquivo JSON por conversa (gravação atômica), por padrão no OneDrive para sincronizar entre PCs.
/// </summary>
internal static class ConversationStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private static readonly Lock WriteGate = new();
    /// <summary>Pasta escolhida nas configurações (vazio = padrão).</summary>
    public static string? CustomFolder { get; set; }

    /// <summary>
    /// Padrão: OneDrive pessoal\WinStatusBar\Conversas (sincroniza e volta depois de formatar o PC);
    /// sem OneDrive pessoal (nunca usa o da empresa), %LOCALAPPDATA%\WinStatusBar\conversas.
    /// </summary>
    public static string DefaultFolder
    {
        get
        {
            // Sempre o OneDrive pessoal (nunca o da empresa).
            // Lido também do registro: o OneDrive pode ter sido configurado depois de a barra abrir.
            if (WinStatusBar.Core.Settings.OneDrivePaths.Personal is { } od)
                return Path.Combine(od, "WinStatusBar", "Conversas");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinStatusBar", "conversas");
        }
    }

    public static string Folder => string.IsNullOrWhiteSpace(CustomFolder) ? DefaultFolder : CustomFolder!;

    // A pasta personalizada pode conter outros documentos. O índice e as operações de escrita
    // só conhecem a raiz legada e as subpastas de serviços usadas pela própria barra.
    private static readonly Dictionary<string, string> Services = new(StringComparer.OrdinalIgnoreCase)
    {
        ["claude"] = "Claude Code", ["codex"] = "Codex", ["gemini"] = "Gemini",
        ["copilot"] = "Microsoft Copilot", ["local"] = "IA local", ["api"] = "API",
        ["deepseek-chat"] = "DeepSeek Chat",
        ["claude-chat"] = "Claude", ["claudechat"] = "Claude", ["chatgpt"] = "ChatGPT",
        ["chatgpt-work"] = "ChatGPT", ["qira"] = "qira", ["antigravity"] = "antigravity", [""] = "Outros"
    };
    private static readonly string[] Subfolders = Services.Values.Distinct().ToArray();
    public static string ServiceFolder(string target) => Services.GetValueOrDefault(target ?? "", "Outros");

    private static bool ValidId(string id) => !string.IsNullOrWhiteSpace(id)
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static IEnumerable<string> Locations(string root)
    {
        if (!Directory.Exists(root) || new DirectoryInfo(root).LinkTarget is not null) yield break;
        yield return root;
        foreach (string service in Subfolders)
        {
            string dir = Path.Combine(root, service);
            if (Directory.Exists(dir) && new DirectoryInfo(dir).LinkTarget is null) yield return dir;
        }
    }

    private static IEnumerable<FileInfo> Candidates(string root) => Locations(root)
        .SelectMany(dir => new DirectoryInfo(dir).EnumerateFiles("*.json", SearchOption.TopDirectoryOnly))
        .Where(file => ValidId(Path.GetFileNameWithoutExtension(file.Name)))
        .GroupBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
        .Where(group => group.Count() == 1).Select(group => group.First());

    // Campos obrigatórios impedem que os valores padrão transformem um JSON alheio em conversa.
    private static SavedConversation? Read(string root, string path, bool rememberVersion = false)
    {
        if (new FileInfo(path).LinkTarget is not null) return null;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var hash = rememberVersion ? SHA256.Create() : null;
        using var hashed = hash is null ? null : new CryptoStream(input, hash, CryptoStreamMode.Read);
        var c = JsonSerializer.Deserialize<SavedConversation>((Stream?)hashed ?? input, Json);
        if (c is null || !ValidId(c.Id) || c.Title is null || c.Target is null || !Services.ContainsKey(c.Target)
            || c.Messages is null || c.Messages.Any(m => m is null || m.Role is not ("user" or "assistant") || m.Content is null)
            || !string.Equals(Path.GetFileName(path), c.Id + ".json", StringComparison.OrdinalIgnoreCase)) return null;
        string full = Path.GetFullPath(path);
        if (!string.Equals(full, Path.GetFullPath(Path.Combine(root, c.Id + ".json")), StringComparison.OrdinalIgnoreCase)
            && !string.Equals(full, Path.GetFullPath(PathFor(root, c)), StringComparison.OrdinalIgnoreCase)) return null;
        if (hash is not null)
            c.VersionOnDisk = new(c.Id, full, Convert.ToHexString(hash.Hash!));
        return c;
    }

    private static string PathFor(string root, SavedConversation c) => Path.Combine(root, ServiceFolder(c.Target), c.Id + ".json");

    private static string? FindUnique(string root, string id)
    {
        if (!ValidId(id)) throw new InvalidDataException("Identificador inválido.");
        string? found = null;
        foreach (string dir in Locations(root))
        {
            string path = Path.Combine(dir, id + ".json");
            if (!File.Exists(path)) continue;
            if (found is not null) throw new InvalidDataException("A conversa tem cópias conflitantes.");
            found = path;
        }
        return found;
    }

    // O resumo e a gravação de uma resposta podem terminar depois da exclusão, inclusive em outro monitor.
    // Consultado na interface ao enviar. Não esperar a trava que lê os arquivos do OneDrive.
    private static readonly ConcurrentDictionary<string, byte> Deleted = new(StringComparer.OrdinalIgnoreCase);

    public static bool WasDeleted(string id)
    {
        try
        {
            return !Deleted.IsEmpty && Deleted.ContainsKey(Path.Combine(Path.GetFullPath(Folder), id));
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    private static void WriteFile(string path, SavedConversation c, bool replace)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(file, c, Json);
            File.Move(tmp, path, overwrite: replace);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>Retorna a pasta em que a conversa foi salva, ou null se a gravação não ocorreu.</summary>
    public static string? Save(SavedConversation c)
    {
        string root;
        lock (WriteGate)
        {
            try
            {
                root = Path.GetFullPath(Folder);
                if (Deleted.ContainsKey(Path.Combine(root, c.Id))) return null;
                string? current = FindUnique(root, c.Id);
                if (!Services.ContainsKey(c.Target) || new DirectoryInfo(root).LinkTarget is not null) return null;
                string path = PathFor(root, c);
                string dir = Path.GetDirectoryName(path)!;
                if (new DirectoryInfo(dir).LinkTarget is not null) return null;
                if (current is not null)
                {
                    var existing = Read(root, current) ?? throw new InvalidDataException("O arquivo não pertence ao histórico.");
                    if (existing.Updated > c.Updated || existing.Messages.Count > c.Messages.Count) return null;
                }
                Directory.CreateDirectory(dir);
                bool replace = string.Equals(current, path, StringComparison.OrdinalIgnoreCase);
                WriteFile(path, c, replace);
                if (current is not null && !replace) File.Delete(current);
            }
            catch (Exception ex) { App.Log("Histórico de conversas: não foi possível salvar: " + ex.Message); return null; }
        }
        if (c.Target == "codex" && c.Session is { Length: > 0 } session && c.Title.Length > 0) CodexThreadName(session, c.Title);
        return root;
    }

    // A conversa pode ter sido reaberta em outra janela enquanto a IA gerava o resumo.
    // Atualiza apenas o resumo da mesma transcrição, sem trocar a sessão nem a data da última mensagem.
    public static bool SaveSummary(string root, string id, DateTimeOffset created,
        IReadOnlyList<(string Role, string Content)> messages, string summary)
    {
        lock (WriteGate)
        {
            try
            {
                if (!string.Equals(root, Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase)
                    || Deleted.ContainsKey(Path.Combine(root, id))
                    || FindUnique(root, id) is not { } path || Read(root, path) is not { } current
                    || current.Created != created || current.Messages.Count != messages.Count
                    || !current.Messages.Select(m => (m.Role, m.Content)).SequenceEqual(messages)) return false;
                current.Summary = current.AiSummary = summary;
                WriteFile(path, current, replace: true);
                return true;
            }
            catch (Exception ex) { App.Log("Histórico de conversas: não foi possível salvar o resumo: " + ex.Message); return false; }
        }
    }

    private static readonly HashSet<string> NamedThreads = new();
    /// <summary>Nome da conversa na barra lateral do app Codex (método oficial thread/name/set), uma vez por título.</summary>
    private static void CodexThreadName(string threadId, string title)
    {
        string name = title.Length > 60 ? title[..59].TrimEnd() + "…" : title;
        lock (NamedThreads) if (!NamedThreads.Add(threadId + "|" + name)) return;
        _ = Task.Run(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (!await WinStatusBar.Core.Ai.Codex.CodexComposer.SetThreadNameAsync(threadId, name, cts.Token))
            {
                lock (NamedThreads) NamedThreads.Remove(threadId + "|" + name);
                App.Log("Histórico do Codex: nome da conversa não aplicado (tentará de novo no próximo salvamento).");
            }
        });
    }

    /// <summary>
    /// Move as conversas antigas (na raiz) para a pasta do serviço de cada uma. Seguro para repetir; retorna quantas
    /// foram movidas. Arquivos ilegíveis ficam onde estão.
    /// </summary>
    public static int Categorize(string? root = null)
    {
        root ??= Folder;
        int moved = 0;
        lock (WriteGate)
        {
            try
            {
                if (!Directory.Exists(root) || new DirectoryInfo(root).LinkTarget is not null) return 0;
                foreach (var file in Directory.EnumerateFiles(root, "*.json", SearchOption.TopDirectoryOnly).ToList())
                {
                    try
                    {
                        var c = Read(root, file);
                        if (c is null || FindUnique(root, c.Id) is null) continue;
                        string target = PathFor(root, c);
                        string dir = Path.GetDirectoryName(target)!;
                        if (new DirectoryInfo(dir).LinkTarget is not null) continue;
                        Directory.CreateDirectory(dir);
                        File.Move(file, target); // nunca substitui uma cópia já existente
                        moved++;
                    }
                    catch (JsonException) { }
                    catch (Exception ex) { App.Log("Histórico de conversas: arquivo mantido na origem. " + ex.Message); }
                }
            }
            catch (Exception ex) { App.Log("Histórico de conversas: pasta indisponível. " + ex.Message); }
        }
        return moved;
    }

    public static List<SavedConversation> List(int max = 200)
    {
        var list = new List<SavedConversation>();
        string root = Folder;
        foreach (var file in Candidates(root).OrderByDescending(f => f.LastWriteTimeUtc))
        {
            if (list.Count >= max) break;
            try { if (Read(root, file.FullName, rememberVersion: true) is { } c) list.Add(c); }
            catch (JsonException) { }
            catch (Exception ex) { App.Log("Histórico de conversas: leitura indisponível. " + ex.Message); }
        }
        return list.OrderByDescending(c => c.Updated).ToList();
    }

    internal sealed record Removal(string Id, string Path, string Digest);
    internal sealed record RemovalPlan(string Root, List<Removal> Items);

    // Só ao pedir a limpeza completa: o menu continua lendo no máximo 80 conversas.
    public static RemovalPlan PrepareClear()
    {
        string root = Path.GetFullPath(Folder);
        var items = new List<Removal>();
        foreach (var file in Candidates(root))
        {
            try
            {
                if (Read(root, file.FullName, rememberVersion: true)?.VersionOnDisk is { } version)
                    items.Add(version);
            }
            catch (JsonException) { }
        }
        return new(root, items);
    }

    public static bool Delete(string id, Removal? expected = null)
    {
        lock (WriteGate)
        {
            try
            {
                string root = Path.GetFullPath(Folder);
                if (FindUnique(root, id) is not { } path || Read(root, path, rememberVersion: true) is not { } current) return false;
                if (expected is not null && expected != current.VersionOnDisk) return false;
                File.Delete(path);
                Deleted.TryAdd(Path.Combine(root, id), 0);
                return true;
            }
            catch (Exception ex) { App.Log("Histórico de conversas: não foi possível apagar. " + ex.Message); return false; }
        }
    }

    public static int Clear(RemovalPlan? confirmed = null)
    {
        var plan = confirmed ?? PrepareClear();
        if (!string.Equals(Path.GetFullPath(Folder), plan.Root, StringComparison.OrdinalIgnoreCase)) return 0;
        return plan.Items.Count(item => Delete(item.Id, item));
    }
}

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
    internal bool HasConflict { get; set; }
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

    private static IEnumerable<IGrouping<string, FileInfo>> Groups(string root) => Locations(root)
        .SelectMany(dir => new DirectoryInfo(dir).EnumerateFiles("*.json", SearchOption.TopDirectoryOnly))
        .Where(file => ValidId(Path.GetFileNameWithoutExtension(file.Name)))
        .GroupBy(file => file.Name, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<FileInfo> Candidates(string root) => Groups(root)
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

    // IDs nunca são reutilizados. O marcador acompanha a pasta entre PCs sem guardar o conteúdo da conversa.
    // Não expira: um computador offline pode reaparecer a qualquer momento.
    private sealed record Deletion(string Id, DateTimeOffset Created, string Digest, DateTimeOffset DeletedAt);

    private static string Sidecar(string directory, string name, string id, string extension)
    {
        string dir = Path.Combine(directory, name);
        string path = Path.Combine(dir, id + extension);
        if (new DirectoryInfo(dir).LinkTarget is not null || new FileInfo(path).LinkTarget is not null)
            throw new InvalidDataException("Atalho inválido na pasta de histórico.");
        return path;
    }

    private static string DeleteMarker(string root, string id) => Sidecar(root, ".wsb-deleted", id, ".deleted");
    private static string IndexPath(string path) => Sidecar(Path.GetDirectoryName(path)!, ".wsb-index",
        Path.GetFileNameWithoutExtension(path), ".card");

    // Só no worker. A consulta rápida da barra continua consultando apenas a memória.
    private static bool DeletedOnDisk(string root, string id)
    {
        string key = Path.Combine(root, id);
        if (Deleted.ContainsKey(key)) return true;
        if (!File.Exists(DeleteMarker(root, id))) return false;
        Deleted.TryAdd(key, 0);
        return true;
    }

    private static void WriteSidecar<T>(string path, T value, bool replace)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(file, value, Json);
            File.Move(tmp, path, overwrite: replace);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    private static void WriteFile(string path, SavedConversation c, bool replace)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var hash = SHA256.Create();
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            using (var hashed = new CryptoStream(file, hash, CryptoStreamMode.Write))
                JsonSerializer.Serialize(hashed, c, Json);
            File.Move(tmp, path, overwrite: replace);
            c.VersionOnDisk = new(c.Id, Path.GetFullPath(path), Convert.ToHexString(hash.Hash!));
            Index(c, new FileInfo(path));
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    // Metadados de turnos antigos podem ter sido completados ao retomar a sessão.
    // Uma continuação só pode substituir o mesmo prefixo de perguntas e respostas.
    private static bool CommonPrefix(SavedConversation a, SavedConversation b) =>
        a.Messages.Zip(b.Messages).All(pair => pair.First.Role == pair.Second.Role
            && pair.First.Content == pair.Second.Content
            && (pair.First.Agent is null || pair.Second.Agent is null || pair.First.Agent == pair.Second.Agent));

    /// <summary>Uma continuação divergente ganha um ID próprio. Retorna a pasta gravada ou null.</summary>
    public static string? Save(SavedConversation c)
    {
        string root;
        lock (WriteGate)
        {
            try
            {
                root = Path.GetFullPath(Folder);
                if (!ValidId(c.Id) || !Services.ContainsKey(c.Target) || new DirectoryInfo(root).LinkTarget is not null
                    || DeletedOnDisk(root, c.Id)) return null;
                // Uma cópia em conflito aberta pelo menu pode ser retomada, mas as duas originais ficam intactas.
                string? current = c.HasConflict ? null : FindUnique(root, c.Id);
                bool branch = c.HasConflict;
                if (current is not null)
                {
                    var existing = Read(root, current) ?? throw new InvalidDataException("O arquivo não pertence ao histórico.");
                    branch = !CommonPrefix(existing, c);
                    if (!branch && (existing.Updated > c.Updated || existing.Messages.Count > c.Messages.Count)) return null;
                }
                if (branch)
                {
                    c.Id = Guid.NewGuid().ToString("N");
                    current = null;
                    c.HasConflict = false;
                    App.Log("Histórico de conversas: continuação divergente salva separadamente.");
                }
                string path = PathFor(root, c);
                string dir = Path.GetDirectoryName(path)!;
                if (new DirectoryInfo(dir).LinkTarget is not null) return null;
                Directory.CreateDirectory(dir);
                bool replace = string.Equals(current, path, StringComparison.OrdinalIgnoreCase);
                WriteFile(path, c, replace);
                if (current is not null && !replace)
                {
                    try { File.Delete(current); ForgetIndex(current); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // A gravação já foi concluída. As duas versões continuam acessíveis no menu.
                        c.HasConflict = true;
                        App.Log("Histórico de conversas: duas cópias preservadas após a troca de serviço. " + ex.Message);
                    }
                }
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
                    || !ValidId(id) || DeletedOnDisk(root, id)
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
                        ForgetIndex(file);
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

    // Índice dispensável, sem transcrições, sessões nem caminhos de projeto. A versão do arquivo é
    // conferida com SHA-256 ao abrir ou apagar, mesmo que tamanho e data coincidam com o índice.
    private sealed record CardIndex(string Id, string Target, string Title, string Summary, string? Model,
        string? ProjectName, DateTimeOffset Updated, int Questions, long Length, long Stamp, string Digest);
    internal sealed record Card(Removal Version, string Target, string Title, string Summary, string? Model,
        string? ProjectName, DateTimeOffset Updated, int Questions, bool Conflict)
    {
        public string Id => Version.Id;
    }

    private static void ForgetIndex(string path)
    {
        try { File.Delete(IndexPath(path)); }
        catch (Exception ex) { App.Log("Histórico: não foi possível limpar o índice. " + ex.Message); }
    }

    private static CardIndex Index(SavedConversation c, FileInfo file)
    {
        var item = new CardIndex(c.Id, c.Target, c.Title, c.Summary ?? "", c.Model, c.ProjectName, c.Updated,
            c.Messages.Count(m => m.Role == "user"), file.Length, file.LastWriteTimeUtc.Ticks, c.VersionOnDisk!.Digest);
        try { WriteSidecar(IndexPath(file.FullName), item, replace: true); }
        catch (Exception ex) { App.Log("Histórico: índice indisponível. " + ex.Message); }
        return item;
    }

    private static CardIndex? ReadIndex(FileInfo file)
    {
        try
        {
            var index = new FileInfo(IndexPath(file.FullName));
            if (!index.Exists || index.Length > 32 * 1024) return null;
            using var input = index.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var item = JsonSerializer.Deserialize<CardIndex>(input, Json);
            return item is { Title: not null, Summary: not null, Digest.Length: 64, Target: not null }
                && string.Equals(file.Name, item.Id + ".json", StringComparison.OrdinalIgnoreCase)
                && Services.ContainsKey(item.Target) && item.Length == file.Length
                && item.Stamp == file.LastWriteTimeUtc.Ticks ? item : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static List<Card> ListCards(int max = 80, CancellationToken cancellation = default)
    {
        string root = Path.GetFullPath(Folder);
        var cards = new List<Card>();
        var files = Groups(root).SelectMany(g => g.Select(f => (File: f, Conflict: g.Count() > 1)));
        foreach (var (file, conflict) in files.OrderByDescending(x => x.File.LastWriteTimeUtc))
        {
            cancellation.ThrowIfCancellationRequested();
            if (cards.Count >= max) break;
            try
            {
                if (file.LinkTarget is not null || DeletedOnDisk(root, Path.GetFileNameWithoutExtension(file.Name))) continue;
                var item = ReadIndex(file);
                if (item is null)
                {
                    // Compatibilidade com arquivos antigos ou índice perdido. Descarta as mensagens a cada arquivo.
                    if (Read(root, file.FullName, rememberVersion: true) is not { } c) continue;
                    item = Index(c, file);
                }
                cards.Add(new(new(item.Id, file.FullName, item.Digest), item.Target, item.Title, item.Summary,
                    item.Model, item.ProjectName, item.Updated, item.Questions, conflict));
            }
            catch (JsonException) { }
            catch (Exception ex) { App.Log("Histórico de conversas: leitura indisponível. " + ex.Message); }
        }
        return cards.OrderByDescending(c => c.Updated).ToList();
    }

    public static SavedConversation? Open(Card card)
    {
        try
        {
            string root = Path.GetFullPath(Folder);
            if (!ValidId(card.Id) || DeletedOnDisk(root, card.Id)
                || !Locations(root).Any(dir => string.Equals(Path.Combine(dir, card.Id + ".json"),
                    card.Version.Path, StringComparison.OrdinalIgnoreCase))) return null;
            var c = Read(root, card.Version.Path, rememberVersion: true);
            if (c is null || c.VersionOnDisk != card.Version)
            {
                ForgetIndex(card.Version.Path);
                return null;
            }
            c.HasConflict = card.Conflict;
            return c;
        }
        catch (Exception ex) { App.Log("Histórico de conversas: não foi possível abrir. " + ex.Message); return null; }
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
                if (expected is not null && expected != current.VersionOnDisk) { ForgetIndex(path); return false; }
                string marker = DeleteMarker(root, id);
                WriteSidecar(marker, new Deletion(id, current.Created, current.VersionOnDisk!.Digest, DateTimeOffset.UtcNow), replace: false);
                try { File.Delete(path); }
                catch { File.Delete(marker); throw; }
                ForgetIndex(path);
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

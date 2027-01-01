#nullable disable
using System.Runtime.Serialization;
using WinStatusBar.Core.Clip;
using System.Runtime.Serialization.Json;

namespace WinStatusBar.Clip;

/// <summary>Um item do historico. Mesmo formato JSON da versao 1 (compativel com o historico existente).</summary>
[DataContract]
public class ClipItem
{
    [DataMember] public string Id;
    [DataMember] public string Kind;          // text | link | image | files
    [DataMember] public string Text;
    [DataMember(EmitDefaultValue = false)] public string CardType;
    [DataMember(EmitDefaultValue = false)] public long PayloadBytes;
    public bool HeaderOnly;
    internal long Revision, DiskTicks, DiskSize;
    internal string LegacyHash { get; set; }
    internal Task BackupJob { get; set; }
    [DataMember] public string Html;
    [DataMember] public string Rtf;
    [DataMember] public List<string> Files;
    // O objeto recebido na captura já informa o tipo. Itens antigos não trazem este campo.
    [DataMember(EmitDefaultValue = false)] public bool? IsFolder;
    [DataMember] public List<string> Backups; // copia de seguranca de cada arquivo (ou null)
    [DataMember] public string ImageFile;
    [DataMember] public int ImgW;
    [DataMember] public int ImgH;
    [DataMember] public string Hash;
    [DataMember] public bool Pinned;
    [DataMember] public DateTime Created;
    [DataMember] public DateTime LastUsed;
    [DataMember] public string Source;

    // Metadados opcionais do cartão. O nome escolhido pode ser removido sem perder a sugestão.
    // Registros e índices antigos não trazem esses campos. O conteúdo e o hash continuam intactos.
    [DataMember(Name = nameof(Name), EmitDefaultValue = false)] string name;
    [DataMember(Name = nameof(AutoName), EmitDefaultValue = false)] string autoName;
    public string Name { get => name ?? ""; set => name = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); }
    public string AutoName { get => autoName ?? ""; set => autoName = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); }
}

/// <summary>Historico salvo em disco: um JSON por item em %APPDATA%\Windows Clipmanager\items. Sem limite.</summary>
public class Store : IDisposable
{
    public readonly record struct Usage(int Count, int Pinned, long Estimated, long LimitedMedia, bool Partial);
    private bool incompleteRead;

    public Usage? MeasureUsage()
    {
        if (!Loaded) return null;
        long estimated = 0, limited = 0;
        int pinned = 0;
        bool partial = incompleteRead;
        foreach (var item in Items)
        {
            long media = MediaBytes(item, out bool incomplete);
            partial |= incomplete;
            estimated += media + Math.Max(0, item.PayloadBytes);
            if (item.Pinned) pinned++;
            else limited += media;
        }
        return new Usage(Items.Count, pinned, estimated, limited, partial);
    }
    public string Dir, ItemsDir, ImagesDir, FilesDir;
    public List<ClipItem> Items = new();
    readonly DataContractJsonSerializer ser = new(typeof(ClipItem));

    static readonly string[] LegacyNames =
    [
        "ClipEterno", "Administrador de clips de Windows", "Gestionnaire de clips Windows",
        "Windows クリップマネージャー", "Windows剪辑管理器"
    ];
    readonly string[] legacyDirs;

    /// <summary>Histórico já carregado (<see cref="Adopt"/>). Antes disso <see cref="Items"/> fica vazia e o painel mostra "Carregando".</summary>
    public bool Loaded { get; private set; }

    /// <param name="load">false: só prepara as pastas; os itens vêm depois por <see cref="ReadItems"/> (em segundo plano)
    /// e <see cref="Adopt"/> (na thread da interface). Assim o painel abre na hora, mesmo com o histórico ainda carregando.</param>
    public Store(bool load = true) : this(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), load) { }

    internal Store(string appData, bool load = true)
    {
        Dir = Path.Combine(appData, "Windows Clipmanager");
        legacyDirs = LegacyNames.Select(name => Path.Combine(appData, name)).ToArray();
        if (!Directory.Exists(Dir))
        {
            foreach (string old in legacyDirs)
            {
                if (!Directory.Exists(old)) continue;
                try
                {
                    if (!ClipItemFiles.Plain(old, true) || !ClipItemFiles.Plain(Path.Combine(old, "items"), true)) continue;
                    Directory.Move(old, Dir);
                    break;
                }
                catch (Exception ex) { Log.Early = "Migração pendente: " + ex.Message; }
            }
        }
        ItemsDir = Path.Combine(Dir, "items");
        ImagesDir = Path.Combine(Dir, "images");
        FilesDir = Path.Combine(Dir, "files");
        Directory.CreateDirectory(ItemsDir);
        Directory.CreateDirectory(ImagesDir);
        Directory.CreateDirectory(FilesDir);
        // O catálogo de emojis abre antes da leitura em segundo plano dos cartões.
        string prefs = Path.Combine(Dir, "emojis.json");
        foreach (string old in legacyDirs)
        {
            if (File.Exists(prefs)) break;
            if (!Directory.Exists(old)) continue;
            try
            {
                string source = Path.Combine(old, "emojis.json");
                if (ClipItemFiles.Plain(old, true) && ClipItemFiles.Plain(Path.Combine(old, "items"), true) &&
                    ClipItemFiles.Plain(source) && ClipItemFiles.Plain(Dir, true)) File.Move(source, prefs);
            }
            catch (Exception ex) { Log.Early = "Preferências de emojis preservadas: " + ex.Message; }
        }
        if (load) Adopt(ReadItems());
    }

    /// <summary>Lê os itens do disco (pode rodar fora da thread da interface). Não altera <see cref="Items"/>.</summary>
    public List<ClipItem> ReadItems()
    {
        var list = new List<ClipItem>();
        foreach (string old in legacyDirs)
            if (Directory.Exists(old))
                try { MergeLegacy(old); }
                catch (Exception ex) { Log.Write("Migração pendente: " + ex.Message); }
        LoadItems(list);
        // Também cobre a reabertura depois de uma interrupção entre a mudança da pasta e o ajuste das cópias.
        foreach (var it in list.Where(i => i.Backups != null))
        {
            bool changed = false;
            for (int i = 0; i < it.Backups.Count; i++)
            {
                string path = it.Backups[i];
                if (string.IsNullOrEmpty(path)) continue;
                foreach (var old in legacyDirs)
                {
                    string prefix = Path.Combine(old, "files", it.Id) + Path.DirectorySeparatorChar;
                    if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string target = Path.Combine(FilesDir, it.Id) + Path.DirectorySeparatorChar;
                    string next = Path.GetFullPath(Path.Combine(target, path[prefix.Length..]));
                    if (!next.StartsWith(target, StringComparison.OrdinalIgnoreCase)) continue;
                    it.Backups[i] = next;
                    changed = true;
                    break;
                }
            }
            if (changed) try { Save(it); } catch { Log.Write("Atualização de caminhos pendente."); }
        }
        return list;
    }

    // Mais de um idioma já foi usado. Mover apenas conjuntos livres, mantendo conflitos no local de origem.
    void MergeLegacy(string old)
    {
        string items = Path.Combine(old, "items"), images = Path.Combine(old, "images"), files = Path.Combine(old, "files");
        if (!ClipItemFiles.Plain(old, true) || !ClipItemFiles.Plain(items, true)) return;
        ClipItemFiles.CheckFolders(ItemsDir, ImagesDir, FilesDir);
        ClipItemFiles.Plain(images, true);
        ClipItemFiles.Plain(files, true);
        string previousIndex = Path.Combine(old, "cartoes-v1.sqlite");
        using var previous = ClipItemFiles.Plain(previousIndex) ? new ClipDiskIndex(previousIndex) : null;
        foreach (string json in Directory.EnumerateFiles(items, "*.json"))
        {
            string id = Path.GetFileNameWithoutExtension(json);
            if (!ClipItemFiles.Valid(id, null) || !ClipItemFiles.Plain(json) || File.Exists(json + ".conflict") ||
                File.Exists(Path.Combine(items, id + ".delete"))) continue;
            string record = Path.Combine(ItemsDir, id + ".json");
            string png = Path.Combine(images, id + ".png"), media = Path.Combine(ImagesDir, id + ".png");
            string src = Path.Combine(files, id), dst = Path.Combine(FilesDir, id);
            bool movedImage = false, movedFiles = false;
            try
            {
                using (var input = File.OpenRead(json)) Decode(input, id);
                if (ClipItemFiles.Plain(record) || ClipItemFiles.Plain(media) || ClipItemFiles.Plain(dst, true) ||
                    ClipItemFiles.Plain(Marker(id)))
                {
                    // Se depois o cartão atual for apagado, não substituí-lo silenciosamente pelo homônimo.
                    using var conflict = new FileStream(json + ".conflict", FileMode.CreateNew, FileAccess.Write);
                    Log.Write("Conflito de histórico preservado em " + old);
                    continue;
                }
                if (ClipItemFiles.Plain(png)) { File.Move(png, media); movedImage = true; }
                if (ClipItemFiles.Plain(src, true)) { Directory.Move(src, dst); movedFiles = true; }
                previous?.Remove(id);
                File.Move(json, record);
            }
            catch (Exception ex)
            {
                if (movedFiles) Directory.Move(dst, src);
                if (movedImage) File.Move(media, png);
                Log.Write("Cartão legado preservado: " + ex.Message);
                continue;
            }
        }
    }

    /// <summary>Passa a usar os itens lidos por <see cref="ReadItems"/> (thread da interface).</summary>
    public void Adopt(List<ClipItem> list)
    {
        Items.AddRange(list);
        Sort();
        Loaded = true;
    }


    // O JSON de cada item continua sendo a fonte oficial, inclusive para versões anteriores.
    // O banco local é um índice descartável. Cabeçalhos, prévias e textos ficam em tabelas separadas.
    public string IndexPath => Path.Combine(Dir, "cartoes-v1.sqlite");
    ClipDiskIndex index;
    public string LoadReport { get; private set; }
    public void Dispose() => Interlocked.Exchange(ref index, null)?.Dispose();

    static byte[] HeaderBytes(ClipItem item)
    {
        using var bytes = new MemoryStream();
        new DataContractJsonSerializer(typeof(ClipItem)).WriteObject(bytes, item);
        return bytes.ToArray();
    }

    static ClipItem Decode(Stream stream, string id)
    {
        var item = (ClipItem)new DataContractJsonSerializer(typeof(ClipItem)).ReadObject(stream);
        if (item == null || !ClipItemFiles.Valid(item.Id, item.ImageFile) ||
            !string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))
            throw new SerializationException("Identificador de item inválido.");
        return item;
    }

    ClipItem ReadJson(string id)
    {
        if (!ClipItemFiles.Valid(id, null)) throw new InvalidDataException("Item inválido.");
        string path = Path.Combine(ItemsDir, id + ".json");
        if (ClipItemFiles.Plain(Marker(id))) throw new IOException("Este cartão aguarda exclusão.");
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Arquivo inválido.");
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return Decode(fs, id);
    }

    public ClipItem ReadFull(ClipItem item) => item.HeaderOnly ? ReadJson(item.Id) : item;

    static string ShortText(string text) => SecretMask.Preview(text ?? "", 1000);

    public string Preview(ClipItem item)
    {
        try
        {
            if (item.HeaderOnly && index?.Preview(item.Id) is { } preview)
            {
                // Os índices antigos guardavam o início cru. Reconsultar o texto caso o corte possa dividir um token.
                if (preview.Length >= 999 && index?.Text(item.Id) is { } original) return ShortText(original);
                return ShortText(preview);
            }
        }
        catch { /* Se o índice falhar, o JSON continua disponível. */ }
        return ShortText(ReadFull(item).Text);
    }

    public HashSet<string> Search(string term, IReadOnlyList<ClipItem> snapshot, CancellationToken ct)
    {
        try { if (index is { } db) return db.Search(term, ct); }
        catch (OperationCanceledException) { throw; }
        catch { }
        var ids = new HashSet<string>();
        foreach (var item in snapshot)
        {
            ct.ThrowIfCancellationRequested();
            try { if (ReadFull(item).Text?.Contains(term, StringComparison.OrdinalIgnoreCase) == true) ids.Add(item.Id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SerializationException) { }
        }
        return ids;
    }

    // Nunca manter texto, HTML ou RTF no conjunto residente, inclusive após novas capturas.
    static void MakeHeader(ClipItem it)
    {
        if (it.Kind == "text") it.CardType = ClipTextKind.Classify(it.Text, it.Html != null || it.Rtf != null);
        it.PayloadBytes = (it.Text?.Length ?? 0) * 2L + (it.Html?.Length ?? 0) + (it.Rtf?.Length ?? 0);
        it.Text = it.Html = it.Rtf = null;
        it.HeaderOnly = true;
    }

    static void AddEntry(ClipDiskIndex db, FileInfo file, ClipItem it)
    {
        it.DiskTicks = file.LastWriteTimeUtc.Ticks;
        it.DiskSize = file.Length;
        string text = it.Text ?? "";
        MakeHeader(it);
        db?.Put(it.Id, file.LastWriteTimeUtc.Ticks, file.Length, HeaderBytes(it), ShortText(text), text);
    }

    void LoadItems(List<ClipItem> into)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int reread = 0;
        HashSet<string> pending;
        void Read(ClipDiskIndex db)
        {
            incompleteRead = false;
            var cached = db?.ReadHeaders();
            foreach (var fi in new DirectoryInfo(ItemsDir).EnumerateFiles("*.json"))
            {
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                string id = Path.GetFileNameWithoutExtension(fi.Name);
                if (!ClipItemFiles.Valid(id, null) || pending.Contains(id)) continue;
                if (cached != null && cached.Remove(id, out var hit) && hit.Ticks == fi.LastWriteTimeUtc.Ticks && hit.Size == fi.Length)
                {
                    using var bytes = new MemoryStream(hit.Header, writable: false);
                    var header = Decode(bytes, id);
                    header.HeaderOnly = true;
                    header.DiskTicks = hit.Ticks;
                    header.DiskSize = hit.Size;
                    header.Text = header.Html = header.Rtf = null;
                    into.Add(header);
                    continue;
                }
                ClipItem full;
                try { full = ReadJson(id); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SerializationException)
                {
                    incompleteRead = true;
                    Log.Write("Falha ao ler um registro do histórico.");
                    db?.Remove(id);
                    continue;
                }
                AddEntry(db, fi, full);
                into.Add(full);
                reread++;
            }
            if (cached != null) foreach (string id in cached.Keys) db.Remove(id);
        }
        try
        {
            var db = index ??= new ClipDiskIndex(IndexPath);
            pending = RecoverDeletions(db);
            db.WriteBatch(() => Read(db));
        }
        catch
        {
            // Falta de espaço ou índice ilegível: nenhum original pode ser perdido ou sobrescrito.
            Dispose();
            into.Clear();
            reread = 0;
            Log.Write("Índice local indisponível. Usando os registros individuais.");
            pending = RecoverDeletions(null);
            Read(null);
        }
        LoadReport = $"{into.Count} itens em {clock.ElapsedMilliseconds} ms ({(index == null ? "sem índice" : "índice")}, {reread} lidos do disco)";
    }

    public void Sort() => Items.Sort((a, b) => a.Pinned != b.Pinned ? (a.Pinned ? -1 : 1) : b.LastUsed.CompareTo(a.LastUsed));

    public void Save(ClipItem it)
    {
        if (!ClipItemFiles.Valid(it.Id, it.ImageFile)) throw new InvalidDataException("Item inválido.");
        string path = Path.Combine(ItemsDir, it.Id + ".json");
        if (ClipItemFiles.Plain(Marker(it.Id))) throw new IOException("Este cartão aguarda exclusão.");
        var record = it;
        if (it.HeaderOnly)
        {
            // Não gravar um cabeçalho vazio sobre a cópia original ao fixar, recopiá-la ou dar um nome.
            record = ReadJson(it.Id);
            if (record.Hash != it.Hash || record.Kind != it.Kind) throw new InvalidDataException("O item mudou no disco.");
            record.Name = it.Name; record.AutoName = it.AutoName; record.Pinned = it.Pinned;
            record.LastUsed = it.LastUsed; record.Source = it.Source; record.IsFolder = it.IsFolder;
            record.Backups = it.Backups;
        }
        string tmp = path + ".tmp";
        ClipItemFiles.Plain(tmp);
        try
        {
            using (var fs = File.Create(tmp)) ser.WriteObject(fs, record);
            File.Move(tmp, path, true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
        ++it.Revision;
        try { AddEntry(index, new FileInfo(path), record); }
        catch { Dispose(); Log.Write("O índice será atualizado na próxima abertura."); }
        it.DiskSize = record.DiskSize;
        it.DiskTicks = record.DiskTicks;
        ForgetMedia(it);
    }

    // Tamanho em disco da midia de cada item (imagem + copias de arquivos), por Id. Com limite de espaco ligado,
    // cada nova copia media todos os arquivos de todos os itens na thread de UI; agora mede so o que mudou.
    readonly Dictionary<string, long> mediaBytes = new();

    /// <summary>Bytes em disco da imagem e das copias de arquivos do item (sem o texto). Guardado ate o item ser salvo ou apagado.</summary>
    public long MediaBytes(ClipItem it) => MediaBytes(it, out _);

    long MediaBytes(ClipItem it, out bool partial)
    {
        partial = false;
        if (it == null) return 0;
        if (it.Id != null) lock (mediaBytes) if (mediaBytes.TryGetValue(it.Id, out long cached)) return cached;
        long n = 0;
        try
        {
            if (ImagePath(it) is { } img)
            {
                if (File.Exists(img)) n += new FileInfo(img).Length;
                else partial = true;
            }
            if (it.Backups != null)
                foreach (var backup in it.Backups)
                {
                    if (backup == null) continue;
                    if (File.Exists(backup)) n += new FileInfo(backup).Length;
                    else partial = true;
                }
        }
        catch { partial = true; }
        if (partial) return n;
        if (it.Id != null) lock (mediaBytes) mediaBytes[it.Id] = n;
        return n;
    }

    void ForgetMedia(ClipItem it)
    {
        if (it?.Id != null) lock (mediaBytes) mediaBytes.Remove(it.Id);
    }

    internal bool TryTogglePin(ClipItem item)
    {
        if (!Items.Contains(item)) return false;
        bool previous = item.Pinned;
        item.Pinned = !previous;
        try { Save(item); return true; }
        catch (Exception ex)
        {
            item.Pinned = previous;
            Log.Write("Falha ao alterar a fixação: " + ex.Message);
            return false;
        }
    }

    internal ClipClearEntry[] PlanClear() => Items.Where(i => !i.Pinned)
        .Select(i => new ClipClearEntry(i, i.Id, i.Revision, i.LastUsed)).ToArray();

    internal async Task<ClipClearResult> ClearUnpinnedAsync(ClipClearEntry[] plan)
    {
        int removed = 0, pending = 0, failed = 0;
        foreach (var entry in plan)
        {
            var item = entry.Item;
            if (item.Pinned || item.Id != entry.Id || item.Revision != entry.Revision || item.LastUsed != entry.LastUsed) continue;
            switch (await DeleteAsync(item))
            {
                case ClipDeletion.Removed: removed++; break;
                case ClipDeletion.Pending: pending++; break;
                case ClipDeletion.Failed: failed++; break;
            }
        }
        return new(removed, pending, failed);
    }

    string Marker(string id) => Path.Combine(ItemsDir, id + ".delete");

    static string DiskVersion(long ticks, long size) => FormattableString.Invariant($"{ticks}/{size}");

    void VerifyVersion(string id, string version)
    {
        string record = Path.Combine(ItemsDir, id + ".json");
        if (!ClipItemFiles.Plain(record)) return;
        var fi = new FileInfo(record);
        if (DiskVersion(fi.LastWriteTimeUtc.Ticks, fi.Length) != version)
            throw new IOException("O registro foi substituído no disco.");
    }

    // O marcador precede a remoção do índice e da interface. Só desaparece quando todas as etapas terminam.
    // A falta de acesso ao índice ou aos arquivos deixa a operação pendente para a próxima abertura.
    HashSet<string> RecoverDeletions(ClipDiskIndex db)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var marker in new DirectoryInfo(ItemsDir).EnumerateFiles("*.delete"))
        {
            string id = Path.GetFileNameWithoutExtension(marker.Name);
            if (!ClipItemFiles.Valid(id, null)) continue;
            ids.Add(id);
            try
            {
                db?.Remove(id);
                ClipItemFiles.CheckFolders(ItemsDir, ImagesDir, FilesDir);
                if (!ClipItemFiles.Plain(marker.FullName) || marker.Length is 0 or > 64) continue;
                VerifyVersion(id, File.ReadAllText(marker.FullName));
                ClipItemFiles.Remove(ItemsDir, ImagesDir, FilesDir, id, null);
                if (db != null) marker.Delete();
            }
            catch (Exception ex) { Log.Write("Exclusão ainda pendente: " + ex.Message); }
        }
        return ids;
    }

    readonly SemaphoreSlim deleting = new(2);
    public void Delete(ClipItem it) => _ = DeleteAsync(it);

    internal async Task<ClipDeletion> DeleteAsync(ClipItem it)
    {
        if (!Items.Contains(it)) return ClipDeletion.Changed;
        string id = it.Id;
        if (!ClipItemFiles.Valid(id, it.ImageFile)) return ClipDeletion.Failed;
        string version = DiskVersion(it.DiskTicks, it.DiskSize);
        string marker = Marker(id);
        try
        {
            ClipItemFiles.CheckFolders(ItemsDir, ImagesDir, FilesDir);
            VerifyVersion(id, version);
            string temp = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(System.Text.Encoding.ASCII.GetBytes(version));
                    file.Flush();
                }
                File.Move(temp, marker);
            }
            catch
            {
                try { File.Delete(temp); } catch { }
                throw;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Exclusão não iniciada: " + ex.Message);
            return ClipDeletion.Failed;
        }

        bool indexed = false;
        try { if (index != null) { index.Remove(id); indexed = true; } }
        catch { Dispose(); }
        Items.Remove(it);
        ForgetMedia(it);
        try
        {
            if (it.BackupJob != null) await it.BackupJob.ConfigureAwait(false);
            await deleting.WaitAsync().ConfigureAwait(false);
            try
            {
                await Task.Run(() =>
                {
                    VerifyVersion(id, version);
                    ClipItemFiles.Remove(ItemsDir, ImagesDir, FilesDir, id, it.ImageFile);
                    if (indexed) File.Delete(marker);
                }).ConfigureAwait(false);
            }
            finally { deleting.Release(); }
            if (indexed) return ClipDeletion.Removed;
            Log.Write("Exclusão pendente no índice do histórico.");
        }
        catch (Exception ex) { Log.Write("Exclusão pendente: " + ex.Message); }
        return ClipDeletion.Pending;
    }

    public ClipItem FindHash(string h) => Items.FirstOrDefault(i => i.Hash == h);

    internal ClipItem FindDuplicate(ClipItem incoming, string legacyHash)
    {
        var hit = FindHash(incoming.Hash);
        if (hit != null || legacyHash == null) return hit;
        var legacy = FindHash(legacyHash);
        if (legacy == null) return null;
        try
        {
            var old = ReadFull(legacy);
            return old.Hash == legacyHash && old.Kind == incoming.Kind && old.Text == incoming.Text &&
                old.Html == incoming.Html && old.Rtf == incoming.Rtf ? legacy : null;
        }
        catch { return null; }
    }

    public string ImagePath(ClipItem it) => it.ImageFile != null && ClipItemFiles.Valid(it.Id, it.ImageFile)
        ? Path.Combine(ImagesDir, it.ImageFile) : null;

    /// <summary>Caminho utilizavel do arquivo i: o original ou, se ele sumiu, a copia de seguranca.</summary>
    public static string ResolveFile(ClipItem it, int i)
    {
        string p = it.Files[i];
        if (File.Exists(p) || Directory.Exists(p)) return p;
        if (it.Backups != null && i < it.Backups.Count && it.Backups[i] != null && File.Exists(it.Backups[i])) return it.Backups[i];
        return null;
    }
}

public static class Log
{
    public static string Early;
    static string path;
    static readonly object gate = new();
    public static void Init(string dir) { path = Path.Combine(dir, "log.txt"); if (Early != null) Write(Early); }
    public static void Write(string s)
    {
        if (path == null) return;
        try
        {
            lock (gate)
            {
                if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024) File.Move(path, path + ".old", true);
                File.AppendAllText(path, DateTime.Now.ToString("s") + "  " + s + Environment.NewLine);
            }
        }
        catch { }
    }
}

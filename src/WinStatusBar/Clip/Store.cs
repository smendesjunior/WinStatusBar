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
    public string Dir, ItemsDir, ImagesDir, FilesDir;
    public List<ClipItem> Items = new();
    readonly DataContractJsonSerializer ser = new(typeof(ClipItem));

    readonly string oldDir;
    readonly bool migrated;

    /// <summary>Histórico já carregado (<see cref="Adopt"/>). Antes disso <see cref="Items"/> fica vazia e o painel mostra "Carregando".</summary>
    public bool Loaded { get; private set; }

    /// <param name="load">false: só prepara as pastas; os itens vêm depois por <see cref="ReadItems"/> (em segundo plano)
    /// e <see cref="Adopt"/> (na thread da interface). Assim o painel abre na hora, mesmo com o histórico ainda carregando.</param>
    public Store(bool load = true) : this(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), load) { }

    internal Store(string appData, bool load = true)
    {
        Dir = Path.Combine(appData, global::WinStatusBar.Core.LocalizedText.T("Windows Clipmanager"));
        oldDir = Path.Combine(appData, "ClipEterno");
        if (!Directory.Exists(Dir) && Directory.Exists(oldDir))
        {
            try { Directory.Move(oldDir, Dir); migrated = true; } catch (Exception ex) { Log.Early = "Migracao falhou: " + ex.Message; }
        }
        ItemsDir = Path.Combine(Dir, "items");
        ImagesDir = Path.Combine(Dir, "images");
        FilesDir = Path.Combine(Dir, "files");
        Directory.CreateDirectory(ItemsDir);
        Directory.CreateDirectory(ImagesDir);
        Directory.CreateDirectory(FilesDir);
        if (load) Adopt(ReadItems());
    }

    /// <summary>Lê os itens do disco (pode rodar fora da thread da interface). Não altera <see cref="Items"/>.</summary>
    public List<ClipItem> ReadItems()
    {
        var list = new List<ClipItem>();
        LoadItems(list);
        if (migrated)
        {
            string oldFiles = Path.Combine(oldDir, "files");
            foreach (var it in list.Where(i => i.Backups != null))
            {
                bool changed = false;
                for (int i = 0; i < it.Backups.Count; i++)
                    if (it.Backups[i] != null && it.Backups[i].StartsWith(oldFiles, StringComparison.OrdinalIgnoreCase))
                    { it.Backups[i] = FilesDir + it.Backups[i][oldFiles.Length..]; changed = true; }
                if (changed) try { Save(it); } catch { }
            }
        }
        return list;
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
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Arquivo inválido.");
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return Decode(fs, id);
    }

    public ClipItem ReadFull(ClipItem item) => item.HeaderOnly ? ReadJson(item.Id) : item;

    static string ShortText(string text)
    {
        if (text == null) return "";
        if (text.Length <= 1000) return text;
        return text[..(char.IsHighSurrogate(text[999]) ? 999 : 1000)];
    }

    public string Preview(ClipItem item)
    {
        try { if (item.HeaderOnly && index?.Preview(item.Id) is { } preview) return preview; }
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
        string text = it.Text ?? "";
        MakeHeader(it);
        db?.Put(it.Id, file.LastWriteTimeUtc.Ticks, file.Length, HeaderBytes(it), ShortText(text), text);
    }

    void LoadItems(List<ClipItem> into)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int reread = 0;
        void Read(ClipDiskIndex db)
        {
            var cached = db?.ReadHeaders();
            foreach (var fi in new DirectoryInfo(ItemsDir).EnumerateFiles("*.json"))
            {
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                string id = Path.GetFileNameWithoutExtension(fi.Name);
                if (!ClipItemFiles.Valid(id, null)) continue;
                if (cached != null && cached.Remove(id, out var hit) && hit.Ticks == fi.LastWriteTimeUtc.Ticks && hit.Size == fi.Length)
                {
                    using var bytes = new MemoryStream(hit.Header, writable: false);
                    var header = Decode(bytes, id);
                    header.HeaderOnly = true;
                    header.Text = header.Html = header.Rtf = null;
                    into.Add(header);
                    continue;
                }
                ClipItem full;
                try { full = ReadJson(id); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SerializationException)
                {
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
            db.WriteBatch(() => Read(db));
        }
        catch
        {
            // Falta de espaço ou índice ilegível: nenhum original pode ser perdido ou sobrescrito.
            Dispose();
            into.Clear();
            reread = 0;
            Log.Write("Índice local indisponível. Usando os registros individuais.");
            Read(null);
        }
        LoadReport = $"{into.Count} itens em {clock.ElapsedMilliseconds} ms ({(index == null ? "sem índice" : "índice")}, {reread} lidos do disco)";
    }

    public void Sort() => Items.Sort((a, b) => a.Pinned != b.Pinned ? (a.Pinned ? -1 : 1) : b.LastUsed.CompareTo(a.LastUsed));

    public void Save(ClipItem it)
    {
        if (!ClipItemFiles.Valid(it.Id, it.ImageFile)) throw new InvalidDataException("Item inválido.");
        string path = Path.Combine(ItemsDir, it.Id + ".json");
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
        using (var fs = File.Create(tmp)) ser.WriteObject(fs, record);
        File.Move(tmp, path, true);
        try { AddEntry(index, new FileInfo(path), record); }
        catch { Dispose(); Log.Write("O índice será atualizado na próxima abertura."); }
        ForgetMedia(it);
    }

    // Tamanho em disco da midia de cada item (imagem + copias de arquivos), por Id. Com limite de espaco ligado,
    // cada nova copia media todos os arquivos de todos os itens na thread de UI; agora mede so o que mudou.
    readonly Dictionary<string, long> mediaBytes = new();

    /// <summary>Bytes em disco da imagem e das copias de arquivos do item (sem o texto). Guardado ate o item ser salvo ou apagado.</summary>
    public long MediaBytes(ClipItem it)
    {
        if (it == null) return 0;
        if (it.Id != null) lock (mediaBytes) if (mediaBytes.TryGetValue(it.Id, out long cached)) return cached;
        long n = 0;
        try
        {
            if (ImagePath(it) is { } img && File.Exists(img)) n += new FileInfo(img).Length;
            if (it.Backups != null) n += it.Backups.Where(b => b != null && File.Exists(b)).Sum(b => new FileInfo(b).Length);
        }
        catch { return n; } // falha de leitura: nao guarda um valor parcial
        if (it.Id != null) lock (mediaBytes) mediaBytes[it.Id] = n;
        return n;
    }

    void ForgetMedia(ClipItem it)
    {
        if (it?.Id != null) lock (mediaBytes) mediaBytes.Remove(it.Id);
    }

    public void Delete(ClipItem it)
    {
        if (!ClipItemFiles.Valid(it.Id, it.ImageFile)) return;
        ForgetMedia(it);
        if (!Items.Remove(it)) return;
        try { index?.Remove(it.Id); } catch { Dispose(); }
        // Arquivos apagados em segundo plano: aplicar um limite pode apagar milhares de itens de uma vez, e isso
        // na thread da interface travava o painel.
        string id = it.Id, img = it.ImageFile;
        Task.Run(() =>
        {
            try { ClipItemFiles.Remove(ItemsDir, ImagesDir, FilesDir, id, img); }
            catch (Exception ex) { Log.Write("Falha ao excluir item do histórico: " + ex.Message); }
        });
    }

    public ClipItem FindHash(string h) => Items.FirstOrDefault(i => i.Hash == h);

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

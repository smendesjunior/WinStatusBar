#nullable disable
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace WinStatusBar.Clip;

/// <summary>Um item do historico. Mesmo formato JSON da versao 1 (compativel com o historico existente).</summary>
[DataContract]
public class ClipItem
{
    [DataMember] public string Id;
    [DataMember] public string Kind;          // text | link | image | files
    [DataMember] public string Text;
    [DataMember] public string Html;
    [DataMember] public string Rtf;
    [DataMember] public List<string> Files;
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
public class Store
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

    // ------------------------------------------------------------------ índice (abertura rápida)
    // Os itens continuam um JSON por arquivo (fonte da verdade, compatível com a versão 1). Abrir milhares de arquivos
    // pequenos levava de 30 a 70 s com o disco frio (5.291 itens, 05/12/2026), e o painel não abria nesse tempo.
    // O índice guarda todos os itens num arquivo só: na abertura, só os arquivos gravados depois dele são lidos de novo.
    [DataContract]
    sealed class IndexFile
    {
        [DataMember] public DateTime SnapshotUtc;
        [DataMember] public List<ClipItem> Items;
    }

    string IndexPath => Path.Combine(Dir, "indice.json");
    readonly DataContractJsonSerializer indexSer = new(typeof(IndexFile));
    int indexStale;

    void LoadItems(List<ClipItem> into)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Dictionary<string, ClipItem> cached = null;
        DateTime snapshot = DateTime.MinValue;
        try
        {
            if (File.Exists(IndexPath))
            {
                using var fs = new FileStream(IndexPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
                var idx = (IndexFile)indexSer.ReadObject(fs);
                cached = new(StringComparer.OrdinalIgnoreCase);
                foreach (var it in idx.Items ?? [])
                    if (it != null && ClipItemFiles.Valid(it.Id, it.ImageFile)) cached[it.Id] = it;
                // Margem para relógios e gravações no mesmo instante: na dúvida, relê o arquivo.
                snapshot = idx.SnapshotUtc.AddSeconds(-2);
            }
        }
        catch (Exception ex) { cached = null; Log.Early = "Índice do histórico ignorado: " + ex.Message; }

        int reread = 0;
        foreach (var fi in new DirectoryInfo(ItemsDir).EnumerateFiles("*.json"))
        {
            if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            string id = Path.GetFileNameWithoutExtension(fi.Name);
            if (cached != null && cached.TryGetValue(id, out var hit) && fi.LastWriteTimeUtc < snapshot) { into.Add(hit); continue; }
            try
            {
                using var fs = fi.OpenRead();
                if (ser.ReadObject(fs) is not ClipItem it || !ClipItemFiles.Valid(it.Id, it.ImageFile)
                    || !string.Equals(it.Id, id, StringComparison.OrdinalIgnoreCase))
                    throw new SerializationException("Identificador de item inválido.");
                into.Add(it);
                reread++;
            }
            catch (Exception ex) { Log.Write("Falha ao ler " + fi.FullName + ": " + ex.Message); }
        }
        LoadReport = $"{into.Count} itens em {clock.ElapsedMilliseconds} ms ({(cached == null ? "sem índice" : "índice")}, {reread} lidos do disco)";
        if (cached == null || reread > 0 || cached.Count != into.Count) Interlocked.Exchange(ref indexStale, 1);
    }

    /// <summary>Como foi a última leitura do histórico (para o log de abertura).</summary>
    public string LoadReport { get; private set; }

    /// <summary>
    /// Grava o índice se algo mudou. Chame na thread que altera <see cref="Items"/> (a da interface): a lista é copiada
    /// ali e a gravação segue em segundo plano. Itens salvos depois da cópia têm arquivo mais novo e são relidos.
    /// </summary>
    public void WriteIndexIfStale()
    {
        if (!Loaded || Interlocked.Exchange(ref indexStale, 0) == 0) return; // nunca grava um índice vazio antes da carga
        var snap = new IndexFile { SnapshotUtc = DateTime.UtcNow, Items = Items.ToList() };
        Task.Run(() =>
        {
            string tmp = IndexPath + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20)) indexSer.WriteObject(fs, snap);
                File.Move(tmp, IndexPath, true);
            }
            catch (Exception ex) { Interlocked.Exchange(ref indexStale, 1); Log.Write("Índice do histórico: " + ex.Message); }
        });
    }

    public void Sort() => Items.Sort((a, b) => a.Pinned != b.Pinned ? (a.Pinned ? -1 : 1) : b.LastUsed.CompareTo(a.LastUsed));

    public void Save(ClipItem it)
    {
        if (!ClipItemFiles.Valid(it.Id, it.ImageFile)) throw new InvalidDataException("Item inválido.");
        string path = Path.Combine(ItemsDir, it.Id + ".json");
        string tmp = path + ".tmp";
        using (var fs = File.Create(tmp)) ser.WriteObject(fs, it);
        File.Move(tmp, path, true);
        Interlocked.Exchange(ref indexStale, 1);
        ForgetMedia(it); // o item mudou (ex.: as copias de seguranca acabaram de ser gravadas): mede de novo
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
        Interlocked.Exchange(ref indexStale, 1);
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

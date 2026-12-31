using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinStatusBar.Core.Ai.Codex.ApiResume;

/// <summary>
/// %LOCALAPPDATA%\WinStatusBar\CodexApiResume: jobs.json (gravado de forma atômica) e uma pasta por continuação
/// (events.jsonl, stderr.txt). Um jobs.json corrompido é posto de lado e registrado no log.
/// </summary>
public sealed class ApiResumeStore(string root)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinStatusBar", "CodexApiResume");

    public string JobsFile => Path.Combine(root, "jobs.json");
    public string FolderOf(string id) => Path.Combine(root, id);
    public string EventsFile(string id) => Path.Combine(FolderOf(id), "events.jsonl");
    public string StderrFile(string id) => Path.Combine(FolderOf(id), "stderr.txt");

    public List<ApiResumeJob> Load(Action<string>? log = null) => Load(out _, log);

    /// <summary>
    /// Lê o registro. <paramref name="corrupt"/>: o arquivo existia mas não era um registro válido (foi posto de lado), então
    /// a lista vazia não quer dizer "nenhuma continuação". Arquivo em uso ou sem permissão: tenta mais duas vezes e, se não
    /// der, lança (IOException ou UnauthorizedAccessException) em vez de fingir que o registro está vazio.
    /// </summary>
    public List<ApiResumeJob> Load(out bool corrupt, Action<string>? log = null)
    {
        corrupt = false;
        List<ApiResumeJob> jobs = [];
        if (ReadJobsFile() is { } text)
        {
            try
            {
                jobs = JsonSerializer.Deserialize<List<ApiResumeJob>>(text, Options) ?? throw new JsonException();
                if (jobs.Any(j => !Valid(j)) || jobs.Select(j => j.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != jobs.Count)
                    throw new JsonException();
            }
            catch (JsonException)
            {
                corrupt = true;
                jobs = [];
                string aside = Path.Combine(root, $"jobs.corrompido-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
                File.Move(JobsFile, aside);
                log?.Invoke($"Continuar pela API: jobs.json corrompido; posto de lado em {Path.GetFileName(aside)}");
            }
        }
        // Uma gravação interrompida pode deixar o índice antigo, mesmo quando o JSON continua válido.
        foreach (var dir in RunFolders())
        {
            var manifest = ReadManifest(dir);
            if (manifest is null) continue;
            int i = jobs.FindIndex(j => j.Id == manifest.Id);
            if (i < 0)
            {
                if (manifest.IsActive || corrupt) jobs.Add(manifest);
                continue;
            }
            var indexed = jobs[i];
            if (indexed.RunId != manifest.RunId)
            {
                if (manifest.IsActive && !indexed.IsActive) jobs[i] = manifest;
                continue;
            }
            if (manifest.IsFinished && indexed.IsActive ||
                manifest.IsActive && (indexed.State == ApiResumeState.Starting && indexed.Pid is null && manifest.Pid is not null
                    || indexed.IsActive && (manifest.StopRequestedAt != null && indexed.StopRequestedAt == null
                    || manifest.ForceRequested && !indexed.ForceRequested)))
                jobs[i] = manifest;
        }
        return jobs;
    }

    private static bool Valid(ApiResumeJob? job) => job != null && Guid.TryParseExact(job.Id, "N", out _)
        && !string.IsNullOrWhiteSpace(job.ThreadId) && job.ExtraDirs != null && Enum.IsDefined(job.State);

    private IEnumerable<string> RunFolders()
    {
        if (!Directory.Exists(root)) yield break;
        foreach (var path in Directory.EnumerateDirectories(root))
            if (Guid.TryParseExact(Path.GetFileName(path), "N", out _) && !IsLink(path)) yield return path;
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static ApiResumeJob? ReadManifest(string dir)
    {
        string path = Path.Combine(dir, "run.json");
        try
        {
            if (IsLink(path)) return null;
            var job = JsonSerializer.Deserialize<ApiResumeJob>(File.ReadAllText(path), Options);
            if (!Valid(job) || job!.Id != Path.GetFileName(dir) || !Guid.TryParseExact(job.RunId, "N", out _))
                throw new JsonException();
            return job;
        }
        catch (FileNotFoundException) { return null; } // pasta antiga, sem manifesto: preservar
        catch (JsonException) { return null; }
    }

    internal const int ReadAttempts = 3;
    internal static TimeSpan ReadRetryDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Texto do jobs.json; null quando ele não existe. Antivírus, backup ou sincronização seguram o arquivo por instantes.</summary>
    private string? ReadJobsFile()
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return File.ReadAllText(JobsFile); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < ReadAttempts) { Thread.Sleep(ReadRetryDelay); }
        }
    }

    public void Save(IEnumerable<ApiResumeJob> jobs) => WriteDurable(JobsFile, jobs.ToList());

    internal void SaveManifest(ApiResumeJob job)
    {
        if (!Valid(job) || !Guid.TryParseExact(job.RunId, "N", out _)) throw new IOException("Identidade de execução inválida.");
        var folder = FolderOf(job.Id);
        Directory.CreateDirectory(folder);
        if (IsLink(folder)) throw new IOException("Pasta da execução redirecionada.");
        WriteDurable(Path.Combine(folder, "run.json"), job);
    }

    private static void WriteDurable<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>Tira os terminados há mais de 7 dias e guarda só os 20 terminados mais novos; os não terminados sempre ficam.</summary>
    public static List<ApiResumeJob> Prune(IEnumerable<ApiResumeJob> jobs, DateTimeOffset now)
    {
        var list = jobs.ToList();
        var finishedKept = list.Where(j => j.IsFinished && now - (j.EndedAt ?? j.UpdatedAt) <= TimeSpan.FromDays(7))
            .OrderByDescending(j => j.EndedAt ?? j.UpdatedAt).Take(20).ToHashSet();
        return list.Where(j => !j.IsFinished || finishedKept.Contains(j)).ToList();
    }

    /// <summary>Só limpa uma execução própria com fim comprovado. Pastas legadas ou sem prova de fim ficam preservadas.</summary>
    public void DeleteOrphanFolders(IEnumerable<ApiResumeJob> kept)
    {
        var ids = kept.Select(j => j.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in RunFolders())
        {
            if (ids.Contains(Path.GetFileName(dir))) continue;
            try
            {
                if (ReadManifest(dir) is not { IsFinished: true, EndedAt: not null }) continue;
                var entries = Directory.GetFileSystemEntries(dir);
                if (entries.Any(p => IsLink(p) || Directory.Exists(p) ||
                    Path.GetFileName(p) is not ("run.json" or "events.jsonl" or "stderr.txt"))) continue;
                foreach (var file in entries.OrderBy(p => Path.GetFileName(p) == "run.json")) File.Delete(file);
                Directory.Delete(dir, recursive: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

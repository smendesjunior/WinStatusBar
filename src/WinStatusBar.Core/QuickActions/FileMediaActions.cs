using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Windows.ApplicationModel.DataTransfer;

namespace WinStatusBar.Core.QuickActions;

/// <summary>Ações locais nos itens selecionados. Resultados são novos arquivos ao lado do primeiro item.</summary>
public static class FileMediaActions
{
    private const string Group = "Arquivos";
    private const int MaxEntries = 50_000;
    private const long MaxExtractedBytes = 4L * 1024 * 1024 * 1024;

    public static IEnumerable<QuickAction> List(QuickTarget t)
    {
        string? disabled = t.Files.Length == 0 ? "Selecione arquivos ou pastas no Explorador." : null;
        bool zip = t.Files.Length > 0 && t.Files.All(p => p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        yield return new("files.extract", "Descompactar ZIP", Group, Extract,
            Disabled: zip ? null : "Selecione um ou mais arquivos ZIP.");
        yield return new("files.zip", "Compactar em ZIP", Group, Compress, Disabled: disabled);
        yield return new("files.rename", "Renomear em lote (cópias)", Group, r => Organize(r, Mode.Number),
            Hint: "Nome base, como Obra para Obra 001, Obra 002…", Disabled: disabled, Required: true);
        yield return new("files.type", "Organizar por tipo (cópias)", Group, r => Organize(r, Mode.Extension), Disabled: disabled);
        yield return new("files.date", "Organizar por data (cópias)", Group, r => Organize(r, Mode.Date), Disabled: disabled);
        yield return new("files.normalize", "Padronizar nomes (cópias)", Group, r => Organize(r, Mode.Standard), Disabled: disabled);
        yield return new("files.duplicates", "Encontrar duplicados", Group, Duplicates, Writes: false, Disabled: disabled);
        yield return new("files.list", "Criar lista de arquivos", Group, Inventory, Disabled: disabled);
        yield return new("files.paths", "Copiar caminhos", Group, CopyPaths, Writes: false, Disabled: disabled);
        yield return new("files.convert", "Converter arquivos", Group,
            Agent: "Converta apenas os arquivos selecionados para o formato solicitado com ferramentas disponíveis. " +
                   "Crie novas cópias na mesma pasta, sem substituir arquivos, instalar programas ou enviar arquivos a sites. " +
                   "Verifique as saídas e informe os caminhos ou a limitação encontrada.",
            Hint: "Formato de destino, como DOCX", UsesAI: true, Required: true, Disabled: disabled);
        foreach (var media in FileMediaConversions.List(t)) yield return media;
    }

    private static Task<string> CopyPaths(ActionRun r) => ActionSta.Run(() =>
    {
        var data = new DataPackage();
        data.SetText(string.Join(Environment.NewLine, r.Target.Files));
        Clipboard.SetContent(data);
        Clipboard.Flush();
        return $"{r.Target.Files.Length} caminho(s) copiado(s).";
    }, r.Token);

    internal static string CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Regex.IsMatch(name, @"^(con|prn|aux|nul|com[1-9¹²³]|lpt[1-9¹²³]) *(?:\.|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new IOException("Nome de arquivo inválido. Use apenas um nome, sem caminhos ou caracteres reservados.");
        return name;
    }

    private static string Available(string folder, string name, bool directory = false)
    {
        string path = Path.Combine(folder, CheckName(name));
        string suffix = directory ? "" : Path.GetExtension(name);
        for (int i = 2; Path.Exists(path); i++)
            path = Path.Combine(folder, $"{name[..^suffix.Length]} ({i}){suffix}");
        return path;
    }

    private static string Parent(ActionRun r)
    {
        r.Token.ThrowIfCancellationRequested();
        var first = r.Target.Files.FirstOrDefault();
        if (first is null || !Path.IsPathFullyQualified(first) ||
            Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(first)) is not { } parent ||
            !Directory.Exists(parent))
            throw new IOException("Selecione arquivos ou pastas em um local disponível.");
        return parent;
    }

    // Materializa a seleção antes de criar a saída. Não segue atalhos de diretórios nem links simbólicos.
    private sealed record Item(string Path, string Relative, bool Directory);
    private static List<Item> Items(ActionRun r)
    {
        var entries = new List<Item>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(string path, string relative, int depth = 0)
        {
            r.Token.ThrowIfCancellationRequested();
            if (depth > 256) throw new IOException("Selecione uma pasta com até 256 níveis de subpastas.");
            if (!seen.Add(path)) return;
            if (entries.Count >= MaxEntries) throw new IOException($"Selecione até {MaxEntries} itens, incluindo subpastas.");
            var attrs = File.GetAttributes(path);
            bool directory = attrs.HasFlag(FileAttributes.Directory);
            if (attrs.HasFlag(FileAttributes.ReparsePoint) && new FileInfo(path).LinkTarget is not null)
                throw new IOException($"Seleção contém um link. Remova-o da seleção: {path}");
            entries.Add(new(path, relative, directory));
            if (directory)
                foreach (var child in Directory.EnumerateFileSystemEntries(path))
                    Visit(child, Path.Combine(relative, CheckName(Path.GetFileName(child))), depth + 1);
        }

        foreach (string raw in r.Target.Files)
        {
            if (!Path.IsPathFullyQualified(raw)) throw new IOException("Caminho incompleto.");
            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            string name = CheckName(Path.GetFileName(path));
            string relative = name;
            for (int i = 2; !roots.Add(relative); i++)
                relative = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
            Visit(path, relative);
        }
        if (entries.Count == 0) throw new IOException("A seleção está vazia.");
        return entries;
    }

    private static List<string> Files(ActionRun r)
    {
        var paths = Items(r).Where(item => !item.Directory).Select(i => i.Path).ToList();
        if (paths.Count == 0) throw new IOException("A seleção não contém arquivos.");
        return paths;
    }

    // A pasta é publicada de uma só vez, depois de verificar a seleção e concluir todas as cópias.
    private static async Task<string> Output(ActionRun r, string name, Func<string, Task> write, bool folder = false)
    {
        string parent = Parent(r);
        string staging = Directory.CreateDirectory(Path.Combine(parent, $".wsb-{Guid.NewGuid():N}")).FullName;
        try
        {
            string path = folder ? staging : Path.Combine(staging, CheckName(name));
            await write(path);
            r.Token.ThrowIfCancellationRequested();
            string target = Available(parent, name, folder);
            if (folder) Directory.Move(path, target);
            else File.Move(path, target);
            return target;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private enum Mode { Number, Extension, Date, Standard }
    private static async Task<string> Organize(ActionRun r, Mode mode)
    {
        string prefix = mode == Mode.Number ? CheckName(r.Input.Trim()) : "";
        var paths = Files(r);
        var label = mode switch
        {
            Mode.Extension => "Por tipo",
            Mode.Date => "Por data",
            Mode.Number => "Renomeados",
            _ => "Padronizados"
        };
        string result = await Output(r, label, async root =>
        {
            int index = 0;
            foreach (string source in paths)
            {
                r.Token.ThrowIfCancellationRequested();
                string extension = Path.GetExtension(source);
                string file = Path.GetFileName(source);
                string? subdir = null;
                switch (mode)
                {
                    case Mode.Extension:
                        subdir = extension.Length > 1 ? extension[1..].ToUpperInvariant() : "Sem extensão";
                        break;
                    case Mode.Date:
                        subdir = File.GetLastWriteTime(source).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case Mode.Number:
                        file = $"{prefix} {++index:D3}{extension}";
                        break;
                    case Mode.Standard:
                        string stem = Regex.Replace(Path.GetFileNameWithoutExtension(file), @"[\s_-]+", "-").Trim('-');
                        file = (stem.Length > 0 ? stem.ToLowerInvariant() : "arquivo") + extension.ToLowerInvariant();
                        break;
                }
                string folder = subdir is null ? root : Directory.CreateDirectory(Path.Combine(root, CheckName(subdir))).FullName;
                string target = Available(folder, file);
                await using (var input = File.OpenRead(source))
                await using (var output = File.Open(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await input.CopyToAsync(output, r.Token);
                File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
            }
        }, folder: true);
        return $"{paths.Count} cópia(s) em {result}";
    }

    private static async Task<string> Inventory(ActionRun r)
    {
        var files = Files(r);
        string result = await Output(r, "Lista de arquivos.txt",
            path => File.WriteAllLinesAsync(path, files, Encoding.UTF8, r.Token));
        return $"{files.Count} arquivo(s) listado(s) em {result}";
    }

    private static async Task<string> Duplicates(ActionRun r)
    {
        var hashes = new Dictionary<string, List<string>>();
        // Arquivo aberto por outro programa, sem permissão ou apagado depois da listagem fica fora da comparação,
        // sem derrubar a dos demais; o resultado diz quantos ficaram de fora.
        int unread = 0;
        static bool Unreadable(Exception e) => e is IOException or UnauthorizedAccessException;
        long? Length(string path)
        {
            try { return new FileInfo(path).Length; }
            catch (Exception e) when (Unreadable(e)) { unread++; return null; }
        }
        var sized = Files(r).Select(p => (Path: p, Length: Length(p))).Where(f => f.Length is not null).ToList();
        foreach (var group in sized.GroupBy(f => f.Length, f => f.Path).Where(g => g.Count() > 1))
        {
            foreach (string path in group)
            {
                r.Token.ThrowIfCancellationRequested();
                string hash;
                try
                {
                    await using var stream = File.OpenRead(path);
                    hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, r.Token));
                }
                catch (Exception e) when (Unreadable(e)) { unread++; continue; }
                if (!hashes.TryGetValue(hash, out var matches)) hashes[hash] = matches = [];
                matches.Add(path);
            }
        }
        string skipped = unread == 0 ? "" : $"{Environment.NewLine}{Environment.NewLine}{unread} arquivo(s) não puderam ser lidos e ficaram fora da comparação.";
        var repeated = hashes.Values.Where(files => files.Count > 1).ToList();
        if (repeated.Count == 0) return "Nenhum arquivo duplicado encontrado." + skipped;
        var summary = new StringBuilder($"{repeated.Count} grupo(s) de arquivos idênticos. Nenhum arquivo removido.");
        foreach (var group in repeated.Take(20))
        {
            summary.AppendLine().AppendLine().AppendLine(string.Join(Environment.NewLine, group.Take(10)));
            if (group.Count > 10) summary.Append($"Mais {group.Count - 10} cópia(s) neste grupo.");
        }
        if (repeated.Count > 20) summary.Append($"Mais {repeated.Count - 20} grupo(s) de duplicados.");
        return summary.ToString().TrimEnd() + skipped;
    }

    private static async Task<string> Compress(ActionRun r)
    {
        var items = Items(r);
        string result = await Output(r, "Arquivos.zip", async path =>
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var item in items)
            {
                r.Token.ThrowIfCancellationRequested();
                string name = item.Relative.Replace('\\', '/');
                var entry = zip.CreateEntry(item.Directory ? name + "/" : name);
                var modified = File.GetLastWriteTime(item.Path);
                if (modified.Year is >= 1980 and <= 2107) entry.LastWriteTime = modified;
                if (item.Directory) continue;
                await using var input = File.OpenRead(item.Path);
                await using var output = entry.Open();
                await input.CopyToAsync(output, r.Token);
            }
        });
        return $"ZIP criado em {result}";
    }

    private static async Task<string> Extract(ActionRun r)
    {
        string result = await Output(r, "Extraídos", async root =>
        {
            int entries = 0;
            long remaining = MaxExtractedBytes;
            byte[] buffer = new byte[65536];
            foreach (var source in r.Target.Files)
            {
                using var zip = ZipFile.OpenRead(source);
                string folder = root;
                if (r.Target.Files.Length > 1)
                    folder = Directory.CreateDirectory(Available(root, Path.GetFileNameWithoutExtension(source), true)).FullName;
                foreach (var entry in zip.Entries)
                {
                    r.Token.ThrowIfCancellationRequested();
                    if (++entries > MaxEntries || entry.Length > remaining)
                        throw new InvalidDataException($"Extraia no máximo {MaxEntries} itens e 4 GB por vez.");
                    remaining -= entry.Length;
                    string name = entry.FullName.Replace('\\', '/');
                    bool directory = name.EndsWith('/');
                    var parts = (directory ? name[..^1] : name).Split('/');
                    // Valida cada parte, inclusive barras iniciais, '..', fluxos NTFS e nomes de dispositivo.
                    string target = parts.Aggregate(folder, (parent, part) => Path.Combine(parent, CheckName(part)));
                    if (directory)
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using var input = entry.Open();
                    await using var output = File.Open(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    // Verificar o tamanho antes de gravar também limita entradas com metadados incorretos.
                    int read;
                    while ((read = await input.ReadAsync(buffer, r.Token)) > 0)
                    {
                        if (output.Position + read > entry.Length) throw new InvalidDataException("Conteúdo do ZIP acima do tamanho declarado.");
                        await output.WriteAsync(buffer.AsMemory(0, read), r.Token);
                    }
                    if (output.Length != entry.Length) throw new InvalidDataException("Tamanho do conteúdo inválido no ZIP.");
                }
            }
        }, folder: true);
        return $"Arquivos extraídos em {result}";
    }
}

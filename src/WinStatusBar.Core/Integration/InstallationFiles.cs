using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace WinStatusBar.Core.Integration;

public static class InstallationFiles
{
    private const string Launcher = "WinStatusBar.exe";
    private sealed record Change(string Relative, string? Before, string? After);
    private sealed record Journal(string Id, Change[] Changes);

    public static bool HasPending(string installDir) => DurableFile.ReadIfPresent(installDir + ".install.json") is not null;

    public static void Replace(Stream payload, string installDir, Action beforeReplace, string? uninstaller = null)
    {
        installDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDir));
        bool recovering = HasPending(installDir);
        if (recovering)
        {
            beforeReplace();
            Recover(installDir);
        }
        PurgeStaleStages(installDir);
        string id = Guid.NewGuid().ToString("N");
        string stage = installDir + ".stage-" + id;
        try
        {
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Read, leaveOpen: true))
                zip.ExtractToDirectory(stage);
            if (!File.Exists(Path.Combine(stage, Launcher)))
                throw new InvalidDataException("Pacote sem WinStatusBar.exe.");
            if (uninstaller is not null) File.Copy(uninstaller, Path.Combine(stage, "Uninstall.exe"), true);
            // Mesmo após recuperar, a extração pode ter demorado e a barra pode ter aberto de novo.
            beforeReplace();
            try { Apply(installDir, id, File.Move); }
            catch
            {
                if (HasPending(installDir)) Recover(installDir);
                throw;
            }
        }
        finally
        {
            // Uma recuperação incompleta fica intacta para a próxima execução.
            if (!HasPending(installDir)) TryRemove(stage);
        }
    }

    // Todos os movimentos são renomeações no mesmo volume. O registro é durável antes da primeira troca.
    internal static void Apply(string installDir, string id, Action<string, string> move)
    {
        string stage = installDir + ".stage-" + id, backup = installDir + ".previous-" + id;
        Directory.CreateDirectory(installDir);
        var changes = new List<Change>();
        var files = RelativeFiles(stage).Union(RelativeFiles(installDir), StringComparer.OrdinalIgnoreCase);
        foreach (string relative in files)
        {
            string? before = Hash(Path.Combine(installDir, relative)), after = Hash(Path.Combine(stage, relative));
            // O processo elevado de sensores pode estar usando um runtime idêntico. Não há motivo para movê-lo.
            if (before != after || IsLauncher(relative)) changes.Add(new(relative, before, after));
        }
        if (!changes.Any(c => IsLauncher(c.Relative) && c.After is not null))
            throw new InvalidDataException("O pacote perdeu o executável da barra.");
        string journal = installDir + ".install.json";
        DurableFile.Write(journal, JsonSerializer.Serialize(new Journal(id, changes.ToArray())), overwrite: false);

        // O executável sai primeiro e só volta depois dos demais arquivos.
        foreach (var change in changes.OrderByDescending(c => IsLauncher(c.Relative)))
        {
            if (change.Before is null) continue;
            string saved = Path.Combine(backup, change.Relative);
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            move(Path.Combine(installDir, change.Relative), saved);
        }
        foreach (var change in changes.OrderBy(c => IsLauncher(c.Relative)))
        {
            string target = Path.Combine(installDir, change.Relative);
            if (change.After is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                move(Path.Combine(stage, change.Relative), target);
            }
            if (Hash(target) != change.After)
                throw new InvalidDataException("Falha ao conferir os arquivos instalados.");
        }
        File.Delete(journal);
        TryRemove(backup);
    }

    private static IEnumerable<string> RelativeFiles(string dir)
    {
        if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("A pasta de instalação precisa ser conferida antes da troca.");
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (string file in Directory.EnumerateFileSystemEntries(dir, "*", options))
        {
            var attributes = File.GetAttributes(file);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("A pasta de instalação contém um link que precisa ser conferido.");
            if (!attributes.HasFlag(FileAttributes.Directory)) yield return Path.GetRelativePath(dir, file);
        }
    }

    private static bool IsLauncher(string name) => name.Equals(Launcher, StringComparison.OrdinalIgnoreCase);

    private static string? Hash(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    // Idempotente, inclusive se a própria recuperação for interrompida. Nunca descarta um arquivo desconhecido.
    private static void Recover(string installDir)
    {
        string journal = installDir + ".install.json";
        var data = JsonSerializer.Deserialize<Journal>(File.ReadAllText(journal));
        if (data?.Changes is not { Length: > 0 } || !Guid.TryParseExact(data.Id, "N", out _)
            || !data.Changes.Any(c => IsLauncher(c.Relative)))
            throw new InvalidDataException("Registro de recuperação inválido. Os arquivos foram preservados.");
        string backup = installDir + ".previous-" + data.Id;
        // Não siga links introduzidos entre duas execuções do instalador.
        if (Directory.Exists(installDir)) _ = RelativeFiles(installDir).Count();
        if (Directory.Exists(backup)) _ = RelativeFiles(backup).Count();
        foreach (var change in data.Changes)
        {
            string relative = change.Relative;
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':')
                || Path.GetRelativePath(installDir, Path.Combine(installDir, relative)) != relative
                || relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(p => p is "" or ".." or "."))
                throw new InvalidDataException("Caminho inválido no registro de recuperação.");
            string? current = Hash(Path.Combine(installDir, relative));
            string? saved = Hash(Path.Combine(backup, relative));
            if ((saved is not null && saved != change.Before)
                || (current != change.Before && ((current is not null && current != change.After) || saved != change.Before)))
                throw new InvalidDataException("Não foi possível conferir a cópia anterior. Os arquivos foram preservados.");
        }

        // Se a cópia já havia terminado, impeça uma abertura no meio da restauração.
        string savedExe = Path.Combine(backup, Launcher);
        if (File.Exists(savedExe) || data.Changes.Any(c => IsLauncher(c.Relative) && c.Before is null))
            File.Delete(Path.Combine(installDir, Launcher));
        foreach (var change in data.Changes.OrderBy(c => IsLauncher(c.Relative)))
        {
            string target = Path.Combine(installDir, change.Relative);
            if (Hash(target) == change.Before) continue;
            if (change.Before is null) File.Delete(target);
            else File.Move(Path.Combine(backup, change.Relative), target, overwrite: true);
            if (Hash(target) != change.Before) throw new InvalidDataException("A restauração ficou incompleta.");
        }
        File.Delete(journal);
        TryRemove(backup);
        TryRemove(installDir + ".stage-" + data.Id);
    }

    private static void PurgeStaleStages(string installDir)
    {
        try
        {
            string? parent = Path.GetDirectoryName(installDir);
            if (parent is null || !Directory.Exists(parent)) return;
            string prefix = Path.GetFileName(installDir) + ".stage-";
            foreach (string dir in Directory.GetDirectories(parent, prefix + "*"))
            {
                string name = Path.GetFileName(dir);
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(name[prefix.Length..], "N", out _))
                    TryRemove(dir);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryRemove(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

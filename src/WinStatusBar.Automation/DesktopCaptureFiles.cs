using System.Diagnostics;
using System.Text.RegularExpressions;

namespace WinStatusBar.Automation;

/// <summary>Arquivos exclusivos da sessão. O modelo pode ler o último até a próxima rodada.</summary>
internal sealed class DesktopCaptureFiles : IDisposable
{
    private readonly string directory;
    private readonly Queue<string> files = new();
    private readonly object gate = new();
    private bool disposed;
    private const int Limit = 32;

    public DesktopCaptureFiles(string? root = null, Func<int, bool>? isActive = null)
    {
        directory = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinStatusBar", "cache", "desktop");
        try
        {
            if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) return;
            var cutoff = DateTime.UtcNow.AddHours(-4);
            int count = 0;
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("observation-*.png")
                .OrderByDescending(f => f.LastWriteTimeUtc))
            {
                var match = Regex.Match(file.Name, @"^observation-([1-9][0-9]{0,9})(?:-[0-9a-f]{32})?\.png$");
                if (!match.Success || !int.TryParse(match.Groups[1].Value, out int pid)
                    || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || (isActive ?? Active)(pid)) continue;
                if (++count > Limit || file.LastWriteTimeUtc <= cutoff) Delete(file.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool Active(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
        catch { return true; }
    }

    internal string Save(Action<Stream> write)
    {
        Directory.CreateDirectory(directory);
        if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Cache de captura indisponível.");
        string file = Path.Combine(directory, $"observation-{Environment.ProcessId}-{Guid.NewGuid():N}.png");
        bool created = false;
        try
        {
            using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                write(stream);
            }
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                files.Enqueue(file);
                if (files.Count > Limit) Delete(files.Dequeue());
            }
            return file;
        }
        catch
        {
            if (created) Delete(file);
            throw;
        }
    }

    private static void Delete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            while (files.TryDequeue(out string? file)) Delete(file);
        }
    }
}

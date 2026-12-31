namespace WinStatusBar.Core.Settings;

/// <summary>A synchronized preference cannot prove who changed this computer's timeout.</summary>
public sealed class HotspotTimeoutJournal(string path, string owner)
{
    private string? Read() => File.Exists(path) ? File.ReadAllText(path) : null;

    private void Save(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(System.Text.Encoding.UTF8.GetBytes(content));
                file.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public async Task ApplyAsync(bool keep, Func<bool> enabled, Func<bool, Task> setEnabled)
    {
        string? state = Read();
        string confirmed = owner + "\nowned";
        if (!keep)
        {
            if (state != confirmed) return;
            if (!enabled() && Read() == confirmed) await setEnabled(true);
            if (!enabled()) throw new IOException("O Windows não confirmou a restauração do tempo limite.");
            if (Read() == confirmed) File.Delete(path);
            return;
        }
        if (!enabled()) return; // No ownership of a timeout already off before the request.
        string pending = owner + "\n" + Guid.NewGuid().ToString("N");
        Save(pending);
        if (Read() != pending || !enabled()) return;
        await setEnabled(false);
        if (enabled() || Read() != pending) throw new IOException("O Windows não confirmou a alteração do tempo limite.");
        try { Save(confirmed); }
        catch
        {
            // Undo only our own just-observed write. A crash leaves an ambiguous pending entry, never authority to restore.
            if (Read() == pending && !enabled()) await setEnabled(true);
            throw;
        }
    }
}

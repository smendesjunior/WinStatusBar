namespace WinStatusBar.Core.Ipc;

/// <summary>Por painel e com um único leitor. O PID sozinho nunca autoriza reaproveitar um caminho.</summary>
public sealed class ProcessPathCache
{
    private readonly Dictionary<uint, (DateTime Started, long Until, string Path)> _paths = [];

    public string? Resolve(NetUsageEntry entry, DateTime startedUtc, long nowMs, Func<string?> read)
    {
        if (entry.FirstEvent is not { } first || startedUtc > first.UtcDateTime)
        {
            _paths.Remove(entry.Pid);
            return null;
        }
        if (_paths.TryGetValue(entry.Pid, out var cached))
        {
            if (cached.Started == startedUtc && nowMs < cached.Until) return cached.Path;
            _paths.Remove(entry.Pid);
        }
        string? path = read();
        if (string.IsNullOrEmpty(path)) return null;
        if (_paths.Count >= 256)
        {
            foreach (var item in _paths)
                if (nowMs >= item.Value.Until) _paths.Remove(item.Key);
        }
        if (_paths.Count < 256) _paths[entry.Pid] = (startedUtc, nowMs + 15_000, path);
        return path;
    }
}

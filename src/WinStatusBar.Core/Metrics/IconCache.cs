namespace WinStatusBar.Core.Metrics;

/// <summary>Cache de imagens da thread da interface. Limita a contagem e os bytes de pixels.</summary>
public sealed class IconCache<T>(int capacity, long maxBytes, Func<long>? clock = null) where T : class
{
    private sealed record Entry(string Key, T? Value, long Weight, string? Version, long Expires);
    private readonly Dictionary<string, LinkedListNode<Entry>> _index = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _usage = new();
    private long Now => clock?.Invoke() ?? Environment.TickCount64;

    public int Count => _index.Count;
    public long Weight { get; private set; }
    public int Generation { get; private set; }

    public bool TryGet(string key, out T? value, string? version = null)
    {
        value = null;
        if (!_index.TryGetValue(key, out var node)) return false;
        if (node.Value.Version != version || node.Value.Expires <= Now)
        {
            Remove(node);
            return false;
        }
        _usage.Remove(node);
        _usage.AddLast(node);
        value = node.Value.Value;
        return true;
    }

    public void Set(string key, T? value, long bytes, string? version = null)
    {
        if (_index.TryGetValue(key, out var old)) Remove(old);
        if (bytes < 0 || bytes > maxBytes || capacity < 1) return;
        while (Count >= capacity || Weight > maxBytes - bytes) Remove(_usage.First!);
        long ttl = value is null ? 10_000 : 300_000;
        _index[key] = _usage.AddLast(new Entry(key, value, bytes, version, Now + ttl));
        Weight += bytes;
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        _index.Remove(node.Value.Key);
        _usage.Remove(node);
        Weight -= node.Value.Weight;
    }

    public void Clear()
    {
        _index.Clear();
        _usage.Clear();
        Weight = 0;
        Generation++;
    }
}

using System.Diagnostics.CodeAnalysis;

namespace WinStatusBar.Core;

/// <summary>
/// Cache de tamanho fixo: ao encher, sai o item usado há mais tempo. Consultar, regravar e criar contam como uso.
/// Não sincroniza sozinho: quem usa em mais de uma thread protege as chamadas com o próprio lock.
/// </summary>
public sealed class RecentCache<TKey, TValue>(int capacity, IEqualityComparer<TKey>? comparer = null) where TKey : notnull
{
    private sealed class Slot(TValue value) { public TValue Value = value; public long Used; }

    private readonly Dictionary<TKey, Slot> _items = new(comparer);
    private long _uses;

    public int Count => _items.Count;

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (_items.TryGetValue(key, out var slot)) { slot.Used = ++_uses; value = slot.Value; return true; }
        value = default;
        return false;
    }

    public void Set(TKey key, TValue value)
    {
        if (_items.TryGetValue(key, out var slot)) slot.Value = value;
        else
        {
            // A ordem das chaves do dicionário não é a de chegada: depois de uma remoção, a entrada nova ocupa o lugar vago.
            if (_items.Count >= capacity) _items.Remove(_items.MinBy(item => item.Value.Used).Key);
            _items[key] = slot = new Slot(value);
        }
        slot.Used = ++_uses;
    }

    public TValue GetOrAdd(TKey key, Func<TValue> create)
    {
        if (TryGet(key, out var value)) return value;
        Set(key, value = create());
        return value;
    }
}

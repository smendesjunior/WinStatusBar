namespace WinStatusBar.Clip;

/// <summary>O índice e os JSON podem ter vindo de uma versão anterior ou de uma restauração parcial.</summary>
internal static class ClipItemFiles
{
    public static bool Valid(string? id, string? image) =>
        !string.IsNullOrEmpty(id) && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        && (image is null || string.Equals(image, id + ".png", StringComparison.OrdinalIgnoreCase));

    public static void Remove(string items, string images, string files, string id, string? image)
    {
        if (!Valid(id, image)) return;
        if (new DirectoryInfo(items).LinkTarget != null || new DirectoryInfo(images).LinkTarget != null ||
            new DirectoryInfo(files).LinkTarget != null) return;
        // Se o registro estiver bloqueado, a próxima leitura precisará também de toda a mídia.
        File.Delete(Path.Combine(items, id + ".json"));
        if (image != null) File.Delete(Path.Combine(images, image));
        var backup = new DirectoryInfo(Path.Combine(files, id));
        if (backup.Exists && backup.LinkTarget == null) backup.Delete(true);
    }
}

/// <summary>Fila temporária durante a leitura do histórico. Mantém os itens mais recentes que cabem.</summary>
internal sealed class PendingCaptures<T>(int maxCount, long maxBytes)
{
    private readonly Queue<(T Item, long Bytes)> _queue = new();
    private long _bytes;

    public int Add(T item, long bytes)
    {
        if (bytes < 0 || bytes > maxBytes || maxCount < 1) return 1;
        int removed = 0;
        while (_queue.Count >= maxCount || _bytes > maxBytes - bytes)
        {
            _bytes -= _queue.Dequeue().Bytes;
            removed++;
        }
        _queue.Enqueue((item, bytes));
        _bytes += bytes;
        return removed;
    }

    public T[] Drain()
    {
        var items = _queue.Select(x => x.Item).ToArray();
        _queue.Clear();
        _bytes = 0;
        return items;
    }
}

/// <summary>
/// Limite de "espaço em disco" do histórico da área de transferência. Como diz a tela de configurações, o limite é
/// das imagens e das cópias de arquivos: o texto dos itens e os itens fixados não entram na conta. Antes, o total
/// incluía texto e fixados, mas só itens com imagem ou cópia podiam sair: quando o texto (ou os fixados) passava do
/// limite sozinho, cada nova cópia apagava todas as imagens e arquivos não fixados e o total continuava acima.
/// </summary>
public static class ClipStorageLimit
{
    /// <summary>
    /// Itens a remover para a mídia dos não fixados caber em <paramref name="limitBytes"/>.
    /// </summary>
    /// <param name="itemsInEvictionOrder">Itens na ordem em que podem sair (o usado há mais tempo primeiro).</param>
    /// <param name="isPinned">Fixados nunca saem nem contam.</param>
    /// <param name="mediaBytes">Bytes em disco da imagem e das cópias de arquivos do item (sem o texto).</param>
    public static List<T> SelectVictims<T>(IEnumerable<T> itemsInEvictionOrder, Func<T, bool> isPinned, Func<T, long> mediaBytes, long limitBytes)
    {
        var victims = new List<T>();
        var candidates = new List<(T Item, long Bytes)>();
        long used = 0;
        foreach (var item in itemsInEvictionOrder)
        {
            if (isPinned(item)) continue;
            long bytes = Math.Max(0, mediaBytes(item));
            used += bytes;
            candidates.Add((item, bytes));
        }
        foreach (var (item, bytes) in candidates)
        {
            if (used <= limitBytes) break;
            if (bytes == 0) continue; // tirar um item sem mídia não libera nada
            used -= bytes;
            victims.Add(item);
        }
        return victims;
    }
}

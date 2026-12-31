namespace WinStatusBar.Clip;

/// <summary>O índice e os JSON podem ter vindo de uma versão anterior ou de uma restauração parcial.</summary>
internal static class ClipItemFiles
{
    public static bool Valid(string? id, string? image) =>
        !string.IsNullOrEmpty(id) && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        && (image is null || string.Equals(image, id + ".png", StringComparison.OrdinalIgnoreCase));

    public static bool Plain(string path, bool directory = false)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        if ((attributes & FileAttributes.ReparsePoint) != 0 || attributes.HasFlag(FileAttributes.Directory) != directory)
            throw new IOException("Caminho de histórico ambíguo.");
        return true;
    }

    public static void CheckFolders(string items, string images, string files)
    {
        if (!Plain(Path.GetDirectoryName(items)!, true) || !Plain(items, true) || !Plain(images, true) || !Plain(files, true))
            throw new IOException("Pasta do histórico indisponível.");
    }

    public static void Remove(string items, string images, string files, string id, string? image)
    {
        if (!Valid(id, image)) throw new InvalidDataException("Item inválido.");
        CheckFolders(items, images, files);
        string record = Path.Combine(items, id + ".json");
        string media = Path.Combine(images, id + ".png");
        string backup = Path.Combine(files, id);
        // Validar também o PNG residual e o arquivo temporário de um salvamento interrompido.
        Plain(record);
        Plain(record + ".tmp");
        Plain(media);
        bool hasBackup = Plain(backup, true);
        File.Delete(record);
        File.Delete(record + ".tmp");
        File.Delete(media);
        if (hasBackup) Directory.Delete(backup, true);
        if (Plain(record) || Plain(record + ".tmp") || Plain(media) || Plain(backup, true))
            throw new IOException("Exclusão do histórico incompleta.");
    }
}

internal enum ClipDeletion { Removed, Pending, Failed, Changed }
internal readonly record struct ClipClearEntry(ClipItem Item, string Id, long Revision, DateTime LastUsed);
internal readonly record struct ClipClearResult(int Removed, int Pending, int Failed);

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

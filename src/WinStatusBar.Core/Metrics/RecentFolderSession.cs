using Windows.ApplicationModel.DataTransfer;

namespace WinStatusBar.Core.Metrics;

/// <summary>Usada na thread da janela. O endereço só fica disponível junto com a leitura que o validou.</summary>
public sealed class RecentFolderSession
{
    private CancellationTokenSource? _load;
    public RecentFolderListing? Current { get; private set; }

    public CancellationToken BeginLoad()
    {
        Invalidate();
        _load = new CancellationTokenSource();
        return _load.Token;
    }

    public void Invalidate()
    {
        Current = null;
        var previous = _load;
        _load = null;
        previous?.Cancel();
        previous?.Dispose();
    }

    public bool Publish(CancellationToken token, string path, IReadOnlyList<RecentFolderItem> items)
    {
        if (_load is null || token != _load.Token || token.IsCancellationRequested || Current is not null) return false;
        if (!Path.IsPathFullyQualified(path)) throw new IOException("Caminho da pasta indisponível.");
        Current = new RecentFolderListing(token, path, items);
        return true;
    }

    public static DataPackageOperation DropOperation(bool shift, DataPackageOperation allowed)
    {
        if (shift && (allowed & DataPackageOperation.Move) != 0) return DataPackageOperation.Move;
        return allowed & DataPackageOperation.Copy;
    }

    public static bool CanDismiss(bool dragging, bool receiving, bool busy) => !dragging && !receiving && !busy;
}

public sealed class RecentFolderListing
{
    public const int VisibleLimit = 120;
    public CancellationToken Token { get; }
    public string Path { get; }
    public IReadOnlyList<RecentFolderItem> Items { get; }

    internal RecentFolderListing(CancellationToken token, string path, IReadOnlyList<RecentFolderItem> items)
        => (Token, Path, Items) = (token, path, items);

    public bool Contains(RecentFolderItem item) => !Token.IsCancellationRequested && Items.Any(i => ReferenceEquals(i, item));

    public (int Matches, IReadOnlyList<RecentFolderItem> Items) Filter(string query)
    {
        if (Token.IsCancellationRequested) return (0, []);
        if (query.Length == 0) return (Items.Count, Items.Take(VisibleLimit).ToArray());
        var page = new List<RecentFolderItem>(VisibleLimit);
        int matches = 0;
        foreach (var item in Items)
        {
            if (!item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
            if (++matches <= VisibleLimit) page.Add(item);
        }
        return (matches, page);
    }

    // O Shell não informa quais itens foram concluídos. São mudanças observadas, sem atribuir sua origem.
    public static IReadOnlyList<string> Changes(IReadOnlyList<RecentFolderItem> before, IReadOnlyList<RecentFolderItem> after)
    {
        var previous = before.ToDictionary(i => i.Path, StringComparer.Ordinal);
        var paths = new List<string>();
        foreach (var item in after)
            if (!previous.Remove(item.Path, out var old) || item != old) paths.Add(item.Path);
        paths.AddRange(previous.Keys);
        return paths;
    }
}

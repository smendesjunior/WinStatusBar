using WinStatusBar.Core.QuickActions;

namespace WinStatusBar.Core.Ai;

public static class RenameDestination
{
    // Nunca trate um diretório como destino implícito. A validação não altera o disco.
    public static string Resolve(string source, string? target)
    {
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)));
        if (parent is null || string.IsNullOrWhiteSpace(target))
            throw new IOException("Informe a origem e o novo nome do item.");
        var name = FileMediaActions.CheckName(Path.GetFileName(target));
        string destination = Path.Combine(parent, name);
        if (target != name && (!Path.IsPathFullyQualified(target) ||
            !Path.GetFullPath(target).Equals(destination, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Renomear mantém o item na mesma pasta. Informe apenas o novo nome.");
        if (Path.Exists(destination))
            throw new IOException("O destino já existe. Nenhum item foi substituído: " + name);
        return destination;
    }
}

namespace WinStatusBar.Core.Ai;

/// <summary>Acima do limite da grade nativa, preserva a tabela completa como texto copiável.</summary>
public static class MarkdownTable
{
    public static bool FitsGrid(IReadOnlyList<string> lines)
    {
        if (lines.Count > 121) return false; // cabeçalho, separador e conteúdo
        int total = 0;
        foreach (string line in lines)
        {
            int count = line.AsSpan().Trim().Trim('|').Count('|') + 1;
            if (count > 24 || (total += count) > 384) return false;
        }
        return true;
    }
}

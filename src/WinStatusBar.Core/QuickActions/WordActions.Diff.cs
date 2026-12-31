using System.Globalization;

namespace WinStatusBar.Core.QuickActions;

public static partial class WordActions
{
    private readonly record struct TextEdit(int Start, int End, string Text);

    // Myers em elementos de texto. Os trechos iguais, inclusive marcas de parágrafo,
    // nunca são atribuídos a Range.Text. Reconstrói do fim para o começo.
    private static List<TextEdit> TextEdits(string old, string next, bool proofreading, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int[] a = [.. StringInfo.ParseCombiningCharacters(old), old.Length];
        int[] b = [.. StringInfo.ParseCombiningCharacters(next), next.Length];
        int n = a.Length - 1, m = b.Length - 1;
        bool Equal(int x, int y) => old.AsSpan(a[x], a[x + 1] - a[x]).SequenceEqual(next.AsSpan(b[y], b[y + 1] - b[y]));
        // Limite para memória e latência da STA, inclusive em respostas que mudam todo o texto.
        int limit = Math.Min(n + m, 512), center = limit + 1;
        var frontier = new int[2 * limit + 3];
        var history = new List<int[]>();
        int Previous(int k, int d, int[] row) =>
            k == -d || k != d && row[center + k - 1] < row[center + k + 1] ? k + 1 : k - 1;

        if (Math.Abs(n - m) <= limit)
            for (int d = 0; d <= limit; d++)
            {
                ct.ThrowIfCancellationRequested();
                for (int k = -d; k <= d; k += 2)
                {
                    int prev = Previous(k, d, frontier);
                    int x = frontier[center + prev] + (prev < k ? 1 : 0), y = x - k;
                    while (x < n && y < m && Equal(x, y)) { x++; y++; }
                    frontier[center + k] = x;
                    if (x == n && y == m) return Reconstruct();
                }
                history.Add((int[])frontier.Clone());
            }

        if (proofreading)
            throw new InvalidOperationException("A revisão alteraria um trecho muito extenso. Selecione trechos menores para preservar a formatação.");
        // Reescritas solicitadas (como tradução e resumo) podem substituir todo o conteúdo.
        int start = 0;
        while (start < Math.Min(n, m) && Equal(start, start)) start++;
        while (n > start && m > start && Equal(n - 1, m - 1)) { n--; m--; }
        return [new(a[start], a[n], next[b[start]..b[m]])];

        List<TextEdit> Reconstruct()
        {
            var edits = new List<TextEdit>();
            int x = n, y = m;
            for (int d = history.Count; d > 0; d--)
            {
                var row = history[d - 1];
                int prev = Previous(x - y, d, row);
                int x0 = row[center + prev], y0 = x0 - prev;
                while (x > x0 && y > y0) { x--; y--; }
                string text = next[b[y0]..b[y]];
                if (edits.Count > 0 && edits[^1].Start == a[x])
                    edits[^1] = new(a[x0], edits[^1].End, text + edits[^1].Text);
                else edits.Add(new(a[x0], a[x], text));
                x = x0;
                y = y0;
            }
            // Uma palavra inserida entre dois termos pode usar qualquer dos dois espaços.
            // Preserve o espaço original com a palavra seguinte e seu estilo.
            for (int i = 0; i < edits.Count; i++)
            {
                var e = edits[i];
                if (e.Start == e.End && e.Start > 0 && old[e.Start - 1] == ' ' && e.Text.EndsWith(' ')
                    && (i + 1 == edits.Count || edits[i + 1].End < e.Start))
                    edits[i] = new(e.Start - 1, e.End - 1, " " + e.Text[..^1]);
            }
            return edits;
        }
    }
}

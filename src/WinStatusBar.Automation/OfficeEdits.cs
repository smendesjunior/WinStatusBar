using System.Globalization;

namespace WinStatusBar.Automation;

internal static class OfficeEdits
{
    // Usa a duplicata da seleção, não a seleção global que pode mudar enquanto o Word responde.
    public static void InsertionPoint(object document, dynamic range)
    {
        if (!ReferenceEquals(document, (object)range.Document))
            throw new InvalidOperationException("O cursor está em outro documento. Ative o documento solicitado e tente de novo.");
        range.Collapse(0); // wdCollapseEnd, preservando o texto selecionado
    }

    public static void EnsureSaved(dynamic document)
    {
        if (!Convert.ToBoolean(document.Saved, CultureInfo.InvariantCulture))
            throw new InvalidOperationException("Há alterações não salvas. Salve explicitamente ou revise o documento antes de fechar.");
    }

    public static FileStream? OpenAttachment(string? path)
    {
        if (path is null) return null;
        return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    public static (int Rows, int Columns, bool Truncated) ReadSize(int rows, int columns)
        => (Math.Min(200, rows), Math.Min(100, columns), rows > 200 || columns > 100);

    public static object[,] Grid(string[][] values, int height, int width)
    {
        int rows = values.Length, cols = values.FirstOrDefault()?.Length ?? 0;
        if (rows == 0 || cols == 0 || values.Any(row => row is null || row.Length != cols))
            throw new ArgumentException("Informe uma matriz retangular. Use texto vazio para limpar uma célula explicitamente.");
        if ((height != 1 || width != 1) && (rows != height || cols != width))
            throw new ArgumentException("As dimensões não correspondem ao intervalo. Use uma única célula como ponto inicial.");
        if ((long)rows * cols > 100_000) throw new ArgumentException("Divida a gravação em blocos de até 100.000 células.");
        var grid = new object[rows, cols];
        for (int i = 0; i < rows; i++)
        for (int j = 0; j < cols; j++)
        {
            string s = values[i][j] ?? throw new ArgumentException("Célula ausente.");
            if (s.Length > 32767 || (s.StartsWith('=') && (s.Length > 8192 || string.IsNullOrWhiteSpace(s[1..]))))
                throw new ArgumentException("Texto ou fórmula inválida no intervalo.");
            grid[i,j] = double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                && double.IsFinite(d) && (!s.StartsWith('0') || s == "0") ? d : s;
        }
        return grid;
    }
}

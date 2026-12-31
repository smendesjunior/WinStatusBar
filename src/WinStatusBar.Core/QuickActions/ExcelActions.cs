using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace WinStatusBar.Core.QuickActions;

/// <summary>Opera na janela do Excel que originou o pedido, sem abrir arquivos nem salvar a pasta.</summary>
public static partial class ExcelActions
{
    private const int MaxCells = 50_000;
    private const string NoSelection = "Selecione um intervalo contínuo de até 50 mil células no Excel.";
    private const string Changed = "A janela, a planilha ou a seleção mudou. Abra Ações novamente.";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string childClass, string? title);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(nint window, uint id, ref Guid iid,
        [MarshalAs(UnmanagedType.IDispatch)] out object result);

    // O objeto nativo de EXCEL7 é a janela da pasta, inclusive se houver várias instâncias abertas.
    private sealed class Selection : IDisposable
    {
        public dynamic Window = null!, Book = null!, Sheet = null!, Cells = null!;
        public string Address = "", Identity = "";
        public int Rows, Columns;

        public static Selection Read(QuickTarget target, bool validate)
        {
            if (target.App != "excel" || target.Window == 0 ||
                GetWindowThreadProcessId(target.Window, out uint pid) == 0 || pid != target.Pid)
                throw new InvalidOperationException(Changed);
            nint desk = FindWindowEx(target.Window, 0, "XLDESK", null);
            nint grid = desk == 0 ? 0 : FindWindowEx(desk, 0, "EXCEL7", null);
            Guid dispatch = new("00020400-0000-0000-C000-000000000046");
            if (grid == 0 || AccessibleObjectFromWindow(grid, 0xfffffff0, ref dispatch, out var window) != 0)
                throw new InvalidOperationException("Não foi possível consultar esta janela do Excel.");
            var state = new Selection { Window = window };
            try
            {
                dynamic w = window;
                state.Cells = w.Selection;
                state.Sheet = state.Cells.Worksheet;
                state.Book = state.Sheet.Parent;
                if ((int)w.Hwnd != (int)target.Window || (int)w.Application.ActiveWindow.Hwnd != (int)target.Window
                    || (string)w.ActiveSheet.Name != (string)state.Sheet.Name)
                    throw new InvalidOperationException(Changed);
                if ((int)state.Cells.Areas.Count != 1 || (double)state.Cells.CountLarge > MaxCells)
                    throw new InvalidOperationException(NoSelection);
                state.Address = (string)state.Cells.Address;
                state.Rows = (int)state.Cells.Rows.Count;
                state.Columns = (int)state.Cells.Columns.Count;
                state.Identity = Fingerprint(grid, (string)state.Book.FullName,
                    (string)state.Sheet.Name, state.Address, (object?)state.Cells.Formula);
                if (validate && state.Identity != target.Identity) throw new InvalidOperationException(Changed);
                return state;
            }
            catch { state.Dispose(); throw; }
        }

        public void Dispose()
        {
            foreach (object? obj in new object?[] { Cells, Sheet, Book, Window })
                if (obj != null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
        }
    }

    internal static string Fingerprint(nint grid, string book, string sheet, string address, object? formula)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(object? value)
        {
            string data = value?.GetType().Name + ":" + Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            hash.AppendData(BitConverter.GetBytes(data.Length));
            hash.AppendData(Encoding.Unicode.GetBytes(data));
        }
        Add(grid); Add(book); Add(sheet); Add(address);
        if (formula is Array range) { foreach (var cell in range) Add(cell); }
        else Add(formula);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static QuickTarget Capture(QuickTarget t)
    {
        if (t.App != "excel") return t;
        try
        {
            using var s = Selection.Read(t, false);
            return t with
            {
                Identity = s.Identity,
                Selection = $"{s.Book.Name} · {s.Sheet.Name}!{s.Address.Replace("$", "")}"
            };
        }
        catch { return t with { Selection = NoSelection, Identity = "" }; }
    }

    public static IEnumerable<QuickAction> List(QuickTarget t)
    {
        string? disabled = t.App == "excel" && t.Identity.Length > 0 ? null : NoSelection;
        QuickAction Local(string id, string name, string? input = null) => new("excel." + id, name, "Excel",
            run => ActionSta.Run(() => Apply(run, id), run.Token), Disabled: disabled, Hint: input, Required: input != null);
        yield return Local("format", "Formatar tabela");
        yield return new("excel.formula", "Criar fórmula", "Excel", r => FormulasAsync(r, false),
            Hint: "Selecione uma célula e descreva o cálculo. Ex.: somar B2:B40", Required: true, UsesAI: true, Disabled: disabled);
        yield return new("excel.fix", "Corrigir fórmulas", "Excel", r => FormulasAsync(r, true), UsesAI: true, Disabled: disabled);
        yield return Local("chart", "Criar gráfico");
        yield return Local("organize", "Organizar planilha");
        yield return Local("duplicates", "Remover linhas duplicadas");
        yield return Local("fill", "Preencher células vazias", "Valor para as células vazias, como 0 ou Pendente");
        yield return Local("split", "Separar texto em colunas", "Separador, como ; ou vírgula");
        yield return Local("pivot", "Criar tabela dinâmica");
        yield return Local("compare", "Comparar planilhas", "Nome da outra aba desta pasta para comparar o mesmo intervalo");
        yield return Local("join", "Juntar planilhas", "Nome da outra aba desta pasta para anexar abaixo dos dados");
        yield return Local("print", "Ajustar para impressão");
        yield return Local("pdf", "Exportar planilha para PDF");
    }

    private static string Apply(ActionRun run, string id, IReadOnlyDictionary<string, string>? formulas = null)
    {
        using var s = Selection.Read(run.Target, true);
        run.Token.ThrowIfCancellationRequested();
        if (id == "pdf")
        {
            try { return Export(s); }
            catch (COMException e)
            {
                throw new InvalidOperationException("O Excel não exportou o PDF. Verifique se a impressora selecionada no Excel está disponível. " + e.Message, e);
            }
        }
        if ((bool)s.Book.ReadOnly || (bool)s.Book.ProtectStructure || (bool)s.Sheet.ProtectContents)
            throw new InvalidOperationException("A planilha está protegida ou em modo somente leitura.");
        if (id == "pivot") return Pivot(s, run.Token);
        if (id is "chart" or "duplicates" && s.Rows < 2)
            throw new InvalidOperationException("Selecione ao menos duas linhas de dados.");
        if (id == "split" && s.Columns != 1)
            throw new InvalidOperationException("Selecione somente uma coluna de texto.");
        if (id == "split") return Split(s, run.Input, run.Token);
        if (id == "fill" && (string.IsNullOrWhiteSpace(run.Input) || run.Input.Length > 32767))
            throw new InvalidOperationException("Informe o valor de preenchimento.");
        if (id == "fill") CheckBlanks((object)s.Cells, s.Rows * s.Columns);
        if (id == "formula" && (formulas is not { Count: > 0 } || formulas.Values.Any(f => !ValidFormula(f))))
            throw new InvalidOperationException("As fórmulas não puderam ser validadas antes da cópia.");
        object? otherValues = null;
        if (id is "compare" or "join")
        {
            dynamic other;
            try { other = s.Book.Worksheets[run.Input.Trim()]; }
            catch { throw new InvalidOperationException("Informe o nome exato de outra aba desta pasta."); }
            if ((int)other.Visible != -1 || (string)other.Name == (string)s.Sheet.Name)
                throw new InvalidOperationException("Selecione outra aba visível.");
            if (id == "join") return Join(s, (object)other, run.Token);
            otherValues = other.Range[s.Address].Value2;
        }

        // O Excel perde a pilha Desfazer ao receber automação. Alterações vão para uma aba duplicada.
        run.Token.ThrowIfCancellationRequested();
        int before = (int)s.Book.Sheets.Count;
        return WriteSheet(() =>
        {
            s.Sheet.Copy(After: s.Sheet);
            return (object)s.Sheet.Next;
        }, copy => PopulateCopy(s, (object)copy, before, run, id, formulas, otherValues), run.Token);
    }

    internal static void CheckBlanks(dynamic cells, int count)
    {
        // CountBlank inclui fórmulas que retornam "". SpecialCells as exclui.
        if (count == 1)
        {
            if (cells.Value2 != null || cells.HasFormula is true)
                throw new InvalidOperationException("A célula já contém uma fórmula ou valor.");
            return;
        }
        try { _ = cells.SpecialCells(4); }
        catch (COMException e) { throw new InvalidOperationException("Não foi possível identificar células vazias no intervalo.", e); }
    }

    internal static string WriteSheet(Func<object> create, Func<dynamic, string> populate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? name = null;
        try
        {
            dynamic output = create();
            name = output.Name;
            ct.ThrowIfCancellationRequested();
            return populate(output);
        }
        catch (PartialActionException) { throw; }
        catch (Exception ex)
        {
            string detail = name is null ? "Não foi possível confirmar a criação da nova aba."
                : $"Resultado parcial na aba “{name}”. A aba original foi preservada.";
            throw new PartialActionException($"{detail} Confira as abas antes de repetir a ação. " +
                (ex is OperationCanceledException ? "Ação interrompida." : ex.Message), ex);
        }
    }

    private static string PopulateCopy(Selection s, dynamic copy, int before, ActionRun run, string id,
        IReadOnlyDictionary<string, string>? formulas, object? otherValues)
    {
        if ((int)s.Book.Sheets.Count != before + 1 || (string)copy.Name != (string)s.Window.ActiveSheet.Name ||
            (string)copy.Name == (string)s.Sheet.Name || (string)copy.Parent.FullName != (string)s.Book.FullName)
            throw new InvalidOperationException("O Excel não confirmou a cópia da aba.");
        run.Token.ThrowIfCancellationRequested();
        dynamic cells = copy.Range[s.Address];
        string detail = "";
        switch (id)
        {
            case "formula":
                int completed = 0;
                try
                {
                    foreach (var (address, formula) in formulas!)
                    {
                        run.Token.ThrowIfCancellationRequested();
                        dynamic cell = copy.Range[address];
                        run.Token.ThrowIfCancellationRequested();
                        cell.Formula = formula;
                        if (cell.HasFormula is not true)
                            throw new InvalidOperationException("O Excel não reconheceu a fórmula na cópia.");
                        completed++;
                    }
                }
                catch (Exception ex)
                {
                    throw new PartialActionException($"Edição parcial na aba “{copy.Name}”. {completed}/{formulas!.Count} fórmula(s) confirmada(s). " +
                        "A aba original foi preservada. Confira a cópia antes de repetir a ação.", ex);
                }
                detail = $"{formulas.Count} fórmula(s) aplicada(s). ";
                break;
            case "format":
                cells.Borders.LineStyle = 1;
                cells.Borders.Color = 0xe8ded8;
                cells.Rows[1].Font.Bold = true;
                cells.Rows[1].Interior.Color = 0x865027;
                cells.Rows[1].Font.Color = 0xffffff;
                cells.Columns.AutoFit();
                break;
            case "organize":
                dynamic used = copy.UsedRange;
                used.Columns.AutoFit();
                used.Rows.AutoFit();
                if (!(bool)copy.AutoFilterMode && (int)used.Rows.Count > 1) used.AutoFilter();
                break;
            case "chart":
                dynamic graph = copy.ChartObjects().Add((double)cells.Left + (double)cells.Width + 12, (double)cells.Top, 460, 280);
                graph.Chart.ChartType = 51; // xlColumnClustered
                graph.Chart.SetSourceData(cells);
                break;
            case "duplicates":
                cells.RemoveDuplicates(Enumerable.Range(1, s.Columns).Cast<object>().ToArray(), 2); // xlNo
                break;
            case "fill":
                if (s.Rows * s.Columns == 1) CheckBlanks((object)cells, 1);
                dynamic blanks = s.Rows * s.Columns == 1 ? cells : cells.SpecialCells(4); // xlCellTypeBlanks
                run.Token.ThrowIfCancellationRequested();
                if (double.TryParse(run.Input, out double number) && double.IsFinite(number))
                    blanks.Value2 = number;
                else
                {
                    blanks.NumberFormat = "@";
                    blanks.Value2 = run.Input;
                }
                break;
            case "compare":
                int count = 0;
                object? values = cells.Value2;
                for (int row = 1; row <= s.Rows; row++)
                {
                    run.Token.ThrowIfCancellationRequested();
                    for (int col = 1; col <= s.Columns; col++)
                    {
                        if (Equals(At(values, row, col), At(otherValues, row, col))) continue;
                        cells.Cells[row, col].Interior.Color = 0x89e8ff;
                        count++;
                    }
                }
                detail = $"{count} diferença(s) de valor em amarelo. ";
                break;
            case "print":
                try
                {
                    copy.PageSetup.Zoom = false;
                    copy.PageSetup.FitToPagesWide = 1;
                    copy.PageSetup.FitToPagesTall = false;
                }
                catch (COMException e)
                {
                    throw new InvalidOperationException($"O Excel não ajustou a cópia “{copy.Name}”. Escolha uma impressora disponível no Excel e tente novamente.", e);
                }
                break;
        }
        return $"{detail}Resultado na aba “{copy.Name}” do Excel. A aba original foi preservada.";
    }

    private static object? At(object? values, int row, int col) =>
        values is object[,] matrix ? matrix[row, col] : values;

    private static string Join(Selection s, dynamic other, CancellationToken ct)
    {
        dynamic first = s.Sheet.UsedRange, second = other.UsedRange;
        if ((int)first.Rows.Count + (int)second.Rows.Count > 1048576)
            throw new InvalidOperationException("As duas abas juntas excedem o limite de linhas de uma planilha.");
        return WriteSheet(() => s.Book.Worksheets.Add(After: s.Sheet), output =>
        {
            first.Copy(Destination: output.Cells[1, 1]);
            ct.ThrowIfCancellationRequested();
            second.Copy(Destination: output.Cells[(int)first.Rows.Count + 1, 1]);
            return $"Planilhas reunidas na aba “{output.Name}” do Excel. Os dados originais foram preservados.";
        }, ct);
    }

    private static string Split(Selection s, string input, CancellationToken ct)
    {
        char delimiter = input.Trim().ToLowerInvariant() switch
        {
            "vírgula" or "virgula" => ',', "espaço" or "espaco" => ' ', "tab" => '\t',
            "ponto e vírgula" => ';', { Length: 1 } one => one[0],
            _ => throw new InvalidOperationException("Informe um caractere, espaço ou tab.")
        };
        var data = SplitData((object?)s.Cells.Value2, s.Rows, delimiter);
        int width = data.GetLength(1);
        return WriteSheet(() => s.Book.Worksheets.Add(After: s.Sheet), output =>
        {
            dynamic range = output.Range[output.Cells[1, 1], output.Cells[s.Rows, width]];
            range.NumberFormat = "@";
            ct.ThrowIfCancellationRequested();
            range.Value2 = data;
            range.Columns.AutoFit();
            return $"Texto separado em {width} colunas na nova aba “{output.Name}”.";
        }, ct);
    }

    internal static object[,] SplitData(object? values, int rows, char delimiter)
    {
        // Meça antes de alocar as partes e a matriz retangular que será enviada ao Excel.
        int width = 1;
        long characters = 0;
        string Text(int row) => At(values, row, 1)?.ToString() ?? "";
        for (int row = 1; row <= rows; row++)
        {
            string text = Text(row);
            characters += text.Length;
            width = Math.Max(width, 1 + text.AsSpan().Count(delimiter));
            if (width > 16384 || (long)width * rows > 500_000 || characters > 8_000_000)
                throw new InvalidOperationException("O resultado seria muito grande. Selecione menos linhas.");
        }
        if (width == 1) throw new InvalidOperationException("O separador não aparece na seleção.");
        var data = new object[rows, width];
        for (int row = 1; row <= rows; row++)
        {
            string[] parts = Text(row).Split(delimiter);
            for (int col = 0; col < parts.Length; col++) data[row - 1, col] = parts[col];
        }
        return data;
    }

    private static string Pivot(Selection s, CancellationToken ct)
    {
        if (s.Rows < 2 || s.Columns < 2)
            throw new InvalidOperationException("Selecione duas ou mais colunas com cabeçalhos e dados.");
        string source = (string)s.Cells.Address[true, true, -4150, true]; // xlR1C1, nome da pasta e aba
        dynamic cache = s.Book.PivotCaches().Create(1, source); // xlDatabase
        return WriteSheet(() => s.Book.Worksheets.Add(After: s.Sheet), output =>
        {
            dynamic table = cache.CreatePivotTable(output.Cells[1, 1]);
            table.PivotFields(1).Orientation = 1;
            table.AddDataField(table.PivotFields(s.Columns));
            return $"Tabela dinâmica na aba “{output.Name}”, agrupada pela primeira coluna com dados da última.";
        }, ct);
    }

    private static string Export(Selection s)
    {
        string folder = (string)s.Book.Path;
        if (!Directory.Exists(folder)) folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string name = string.Join("_", ((string)s.Sheet.Name).Split(Path.GetInvalidFileNameChars()));
        string temp = Path.Combine(folder, $"WinStatusBar-{Guid.NewGuid():N}.pdf");
        try
        {
            s.Sheet.ExportAsFixedFormat(0, temp);
            string result = Path.Combine(folder, name + ".pdf");
            for (int i = 2; File.Exists(result); i++) result = Path.Combine(folder, $"{name} ({i}).pdf");
            File.Move(temp, result);
            return $"PDF criado em {result}";
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

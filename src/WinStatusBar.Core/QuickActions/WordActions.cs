using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace WinStatusBar.Core.QuickActions;

/// <summary>Acessa apenas o documento da janela capturada, inclusive se houver várias instâncias do Word.</summary>
public static partial class WordActions
{
    private const string Changed = "A janela, o documento ou a seleção do Word mudou. Abra Ações novamente.";
    private const string SelectText = "Selecione um trecho de texto no Word.";
    private const int MaxSelection = 24000;

    public static QuickTarget Capture(QuickTarget t)
    {
        if (t.App != "winword") return t;
        try { return WithWindow(t, window => Snapshot(t, (object)window)); }
        catch { return t with { Selection = "Word indisponível", Identity = "", Text = "" }; }
    }

    private static QuickTarget Snapshot(QuickTarget t, dynamic window)
    {
        dynamic doc = window.Document, selection = window.Selection, range = selection.Range;
        int start = range.Start, end = range.End;
        string selected = start < end && (int)selection.Type == 2 && end - start <= MaxSelection
            ? (string?)range.Text ?? "" : "";
        string label = (string)doc.Name;
        if (end > start)
            label += end - start > MaxSelection ? " · seleção extensa" : $" · {end - start} caracteres selecionados";
        string id = $"{doc.FullName}\0{range.StoryType}:{selection.Type}:{start}:{end}\0{selected}";
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
        return t with { Text = selected, Selection = label, Identity = key };
    }

    public static IEnumerable<QuickAction> List(QuickTarget t)
    {
        string? unavailable = t.App != "winword" || t.Identity.Length == 0 ? "Abra um documento no Word." : null;
        string? needsSelection = unavailable ?? (string.IsNullOrWhiteSpace(t.Text) ? SelectText : null);
        QuickAction Selection(string id, string label, string instruction, string? hint = null) =>
            new("word." + id, label, "Word", run => Rewrite(run, label, instruction, id == "correct"), UsesAI: true, Disabled: needsSelection, Hint: hint);
        QuickAction Local(string id, string label, Func<dynamic, dynamic, string> action, bool selection = false) =>
            new("word." + id, label, "Word", run => Edit(run, label, action), Disabled: selection ? needsSelection : unavailable);

        yield return Selection("correct", "Corrigir texto selecionado", "Corrija apenas ortografia, gramática e pontuação.");
        yield return Selection("improve", "Melhorar texto selecionado", "Melhore a clareza e a fluidez do texto.");
        yield return new("word.document", "Corrigir documento inteiro", "Word", CorrectDocument, UsesAI: true, Disabled: unavailable);
        yield return Local("format", "Padronizar formatação", (doc, _) => Format(doc, false));
        yield return Local("abnt", "Ajustar formatação básica à ABNT", (doc, _) => Format(doc, true));
        yield return Local("headings", "Organizar títulos e subtítulos", (doc, _) =>
        {
            int n = 0;
            foreach (dynamic p in doc.Paragraphs)
            {
                int level = p.OutlineLevel;
                if (level is < 1 or > 9) continue;
                p.Range.Style = (string)doc.Styles[-1 - level].NameLocal; // wdStyleHeading1…9, independente do idioma do Word
                p.KeepWithNext = -1;
                n++;
            }
            return n == 1 ? "Um título padronizado pelo nível de estrutura." : n > 0 ? $"{n} títulos padronizados pelo nível de estrutura." : "Nenhum título com nível de estrutura.";
        });
        yield return Local("toc", "Criar ou atualizar sumário", (doc, range) =>
        {
            if ((int)doc.TablesOfContents.Count > 0)
            {
                foreach (dynamic toc in doc.TablesOfContents) toc.Update();
                return "Sumário atualizado.";
            }
            if ((int)range.StoryType != 1) throw new InvalidOperationException("Posicione o cursor no corpo do documento.");
            range.Collapse(1); // wdCollapseStart: inserir, sem substituir a seleção
            doc.TablesOfContents.Add(range, true, 1, 3);
            return "Sumário inserido na posição do cursor.";
        });
        yield return Local("tables", "Ajustar tabelas à página", (doc, _) =>
        {
            int n = doc.Tables.Count;
            foreach (dynamic table in doc.Tables) table.AutoFitBehavior(2); // wdAutoFitWindow
            return n == 1 ? "Uma tabela ajustada à largura disponível." : n > 0 ? $"{n} tabelas ajustadas à largura disponível." : "Nenhuma tabela no documento.";
        });
        yield return Local("blanks", "Remover páginas em branco", (doc, _) => RemoveBlanks(doc));
        yield return Local("pages", "Inserir numeração de páginas", (doc, _) =>
        {
            int n = 0;
            foreach (dynamic section in doc.Sections)
            {
                dynamic numbers = section.Footers[1].PageNumbers;
                if ((int)numbers.Count != 0 || (int)section.Headers[1].PageNumbers.Count != 0) continue;
                numbers.Add(2); // wdAlignPageNumberRight
                n++;
            }
            return n > 0 ? "Numeração inserida no rodapé." : "Já há numeração de páginas.";
        });
        yield return new("word.pdf", "Exportar para PDF", "Word", run => ActionSta.Run(() =>
            Checked(run, (doc, _) => ExportPdf(doc), readOnly: true), run.Token), Disabled: unavailable);

        if (t.App != "winword") yield break;
        yield return Selection("formal", "Tornar mais formal", "Use linguagem profissional e formal.");
        yield return Selection("simplify", "Simplificar", "Simplifique a redação sem perder informações.");
        yield return Selection("summarize", "Resumir", "Resuma o trecho mantendo os principais fatos.");
        yield return Selection("translate", "Traduzir", "Traduza para o idioma indicado. Sem indicação, use inglês para texto em português e português para os demais.", "Idioma de destino");
        yield return Selection("bullets", "Transformar em tópicos", "Organize o trecho em tópicos com • e uma linha por tópico.");
        yield return Selection("reply", "Responder", "Escreva uma resposta ao trecho sem inventar compromissos ou fatos.");
        yield return Local("upper", "Converter em maiúsculas", (_, range) => { range.Case = 1; return "Texto em maiúsculas."; }, true);
        yield return Local("lower", "Converter em minúsculas", (_, range) => { range.Case = 0; return "Texto em minúsculas."; }, true);
        yield return Local("clear", "Remover formatação", (_, range) => { range.Font.Reset(); return "Formatação de caracteres removida."; }, true);
    }

    private static string Checked(ActionRun run, Func<dynamic, dynamic, string> action, bool readOnly = false)
    {
        QuickTarget t = run.Target;
        return WithWindow(t, window =>
        {
            if (t.Identity.Length == 0 || Snapshot(t, (object)window).Identity != t.Identity)
                throw new InvalidOperationException(Changed);
            dynamic doc = window.Document;
            if (!readOnly && ((bool)doc.ReadOnly || (int)doc.ProtectionType != -1))
                throw new InvalidOperationException("O documento está protegido ou em modo somente leitura.");
            run.Token.ThrowIfCancellationRequested();
            return action(doc, window.Selection.Range.Duplicate);
        });
    }

    // Todas as alterações de uma ação são agrupadas no Desfazer do Word. Nunca salva nem fecha o documento.
    private static Task<string> Edit(ActionRun run, string label, Func<dynamic, dynamic, string> action) =>
        ActionSta.Run(() => Checked(run, (doc, range) =>
        {
            dynamic undo = doc.Application.UndoRecord;
            run.Token.ThrowIfCancellationRequested();
            undo.StartCustomRecord("WinStatusBar · " + label);
            try { run.Token.ThrowIfCancellationRequested(); return action(doc, range); }
            finally { undo.EndCustomRecord(); }
        }), run.Token);

    private static string Format(dynamic doc, bool abnt)
    {
        dynamic normal = doc.Styles[-1]; // wdStyleNormal
        if (abnt)
        {
            dynamic page = doc.PageSetup;
            page.PaperSize = 7; // wdPaperA4
            page.TopMargin = page.LeftMargin = 3f * 72 / 2.54f;
            page.BottomMargin = page.RightMargin = 2f * 72 / 2.54f;
            normal.Font.Name = "Arial";
            normal.Font.Size = 12;
            normal.ParagraphFormat.LineSpacingRule = 1; // wdLineSpace1pt5
            normal.ParagraphFormat.Alignment = 3;
        }
        else
        {
            normal.Font.Name = "Arial";
            normal.Font.Size = 11;
            normal.ParagraphFormat.SpaceAfter = 6;
            normal.ParagraphFormat.LineSpacingRule = 0;
        }
        return abnt ? "Estilo Normal, papel A4 e margens ajustados. Revise as exigências específicas do trabalho."
            : "Estilo Normal padronizado em Arial 11, espaço simples e 6 pt após o parágrafo.";
    }

    private static string RemoveBlanks(dynamic doc)
    {
        // Só apaga páginas vazias delimitadas por quebras manuais. Preserva quebras de seção, desenhos e tabelas.
        int count = 0;
        int pages = doc.ComputeStatistics(2);
        for (int i = pages - 1; i >= 1; i--)
        {
            int start = doc.GoTo(1, 1, i).Start, end = doc.GoTo(1, 1, i + 1).Start;
            if (end <= start) continue;
            dynamic page = doc.Range(start, end);
            string s = ((string)page.Text).TrimEnd('\r');
            if (!s.EndsWith('\f') || s[..^1].Trim(' ', '\r', '\t').Length != 0 ||
                (int)page.Fields.Count != 0 || (int)page.Comments.Count != 0 || (int)page.Bookmarks.Count != 0 ||
                (int)page.ShapeRange.Count != 0 || (int)page.ContentControls.Count != 0) continue;
            dynamic check = page.Duplicate.Find;
            if (!(bool)check.Execute("^m", false, false, false, false, false, true, 0, false)) continue;
            page.Delete();
            count++;
        }
        return count == 1 ? "Uma página em branco removida." : count > 0 ? $"{count} páginas em branco removidas."
            : "Nenhuma página vazia com quebra manual que possa ser removida com segurança.";
    }

    private static string ExportPdf(dynamic doc)
    {
        string folder = doc.Path;
        if (!Directory.Exists(folder)) folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string name = Path.GetFileNameWithoutExtension((string)doc.Name);
        string temp = Path.Combine(folder, $".{Guid.NewGuid():N}.pdf");
        try
        {
            doc.ExportAsFixedFormat(temp, 17); // wdExportFormatPDF
            string dest = Path.Combine(folder, name + ".pdf");
            for (int i = 2; File.Exists(dest); i++) dest = Path.Combine(folder, $"{name} ({i}).pdf");
            File.Move(temp, dest);
            return "PDF exportado para " + dest;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static T WithWindow<T>(QuickTarget t, Func<dynamic, T> read)
    {
        if (t.App != "winword" || t.Window == 0 || GetWindowThreadProcessId(t.Window, out uint pid) == 0 || pid != t.Pid)
            throw new InvalidOperationException(Changed);
        nint pane = 0;
        EnumChildWindows(t.Window, (hwnd, _) =>
        {
            var name = new StringBuilder(64);
            GetClassNameW(hwnd, name, name.Capacity);
            if (name.ToString() != "_WwG") return true;
            pane = hwnd;
            return false;
        }, 0);
        Guid dispatch = new("00020400-0000-0000-C000-000000000046");
        if (pane == 0 || AccessibleObjectFromWindow(pane, 0xfffffff0, ref dispatch, out var window) != 0 || window is null)
            throw new InvalidOperationException(Changed);
        try
        {
            dynamic w = window;
            if ((int)w.Hwnd != (int)t.Window || (int)w.Application.ActiveWindow.Hwnd != (int)t.Window)
                throw new InvalidOperationException(Changed);
            return read(w);
        }
        finally { Marshal.ReleaseComObject(window); }
    }

    private delegate bool EnumWindow(nint hwnd, nint data);
    [DllImport("user32")] private static extern bool EnumChildWindows(nint hwnd, EnumWindow callback, nint data);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, StringBuilder name, int count);
    [DllImport("oleacc")] private static extern int AccessibleObjectFromWindow(nint hwnd, uint id, ref Guid iid, [MarshalAs(UnmanagedType.IDispatch)] out object window);
}

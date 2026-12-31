using System.Runtime.InteropServices;
using System.Text;

namespace WinStatusBar.Services;

/// <summary>
/// Texto real da janela anterior ao chat, sem instalar nada: seleção (UI Automation do Windows), documento do Word e
/// planilha do Excel abertos (COM do próprio Office, inclui alterações não salvas) e, nos navegadores, endereço e texto
/// da página inteira (árvore de acessibilidade do Chromium/Firefox). Só leitura; nunca ativa, rola ou altera o app.
/// </summary>
internal static class ScreenText
{
    /// <param name="Selection">Texto selecionado, se houver.</param>
    /// <param name="Url">Endereço da aba (navegadores).</param>
    /// <param name="Body">Texto completo do documento, planilha ou página.</param>
    /// <param name="Source">Descrição da origem do texto (para a IA).</param>
    /// <param name="Kind">"word", "excel", "web" ou "app".</param>
    public sealed record Result(string? Selection, string? Url, string? Body, string Source, string Kind, string? Name = null);

    public const int MaxSelection = 4000, MaxBody = 200_000;

    public static Result? Read(IntPtr top, string process, string title)
    {
        try
        {
            if (process.Equals("WINWORD", StringComparison.OrdinalIgnoreCase)) return FromWord(top) ?? FromUia(top, process);
            if (process.Equals("EXCEL", StringComparison.OrdinalIgnoreCase)) return FromExcel(top) ?? FromUia(top, process);
            // Seleção explícita tem prioridade sobre a página/janela inteira, inclusive em apps Electron.
            if (ReadSelection(top, process) is { } selected) return selected;
            if (Core.QuickActions.WebMailActions.IsBrowser(process)) return FromBrowser(top, process);
            return null;
        }
        catch (Exception ex) { App.Log("Contexto (texto): " + ex.GetType().Name); return null; }
    }

    // ------------------------------------------------------------------ Office (COM do app aberto)
    internal static bool SameWindow(nint top, long handle) => top != 0 && top.ToInt64() == handle;

    // O objeto ativo pode pertencer a outra instância. Não escolher documento pelo título, nem pelo foco do aplicativo.
    internal static object? OfficeWindow(nint top, dynamic windows)
    {
        object? match = null;
        int count = windows.Count;
        for (int i = 1; i <= count; i++)
        {
            dynamic window = windows.Item(i);
            if (!SameWindow(top, (long)window.Hwnd)) continue;
            if (match is not null) return null;
            match = window;
        }
        return match;
    }

    private static Result? FromWord(nint top)
    {
        if (Active("Word.Application") is not { } app) return null;
        try
        {
            dynamic word = app;
            dynamic? window = OfficeWindow(top, word.Windows);
            if (window is null) return null;
            dynamic doc = window.Document;
            string? selection = null;
            try
            {
                dynamic sel = window.Selection;
                if ((int)sel.Type != 1 /* wdSelectionIP: só o cursor */) selection = Clean((string)sel.Text, MaxSelection);
            }
            catch { }
            string body = Clean((string)doc.Content.Text, MaxBody);
            string full = (string)doc.FullName;
            bool saved = (bool)doc.Saved;
            if (!SameWindow(top, (long)window.Hwnd)) return null;
            return new(selection, null, body, $"Documento do Word aberto: {full}{(saved ? string.Empty : " (com alterações ainda não salvas, incluídas no texto)")}",
                "word", (string)doc.Name);
        }
        finally { Marshal.FinalReleaseComObject(app); }
    }

    private static Result? FromExcel(nint top)
    {
        if (Active("Excel.Application") is not { } app) return null;
        try
        {
            dynamic excel = app;
            dynamic? window = OfficeWindow(top, excel.Windows);
            if (window is null) return null;
            dynamic sheet = window.ActiveSheet;
            dynamic book = sheet.Parent;
            string? selection = null;
            try
            {
                dynamic sel = window.RangeSelection;
                if ((int)sel.Areas.Count == 1 && (string)sel.Parent.Name == (string)sheet.Name)
                {
                    string address = ((string)sel.Address).Replace("$", string.Empty);
                    string cells = RangeText(sel, 200, 40, MaxSelection);
                    if (cells.Length > 0) selection = $"Células {address}:\n{cells}";
                }
            }
            catch { }
            string used = RangeText(sheet.UsedRange, 2000, 60, MaxBody);
            if (!SameWindow(top, (long)window.Hwnd) || (string)window.ActiveSheet.Name != (string)sheet.Name
                || (string)window.ActiveSheet.Parent.FullName != (string)book.FullName) return null;
            return new(selection, null, used, $"Planilha do Excel aberta: {(string)book.FullName} · aba \"{(string)sheet.Name}\" (valores TSV da área usada)",
                "excel", (string)book.Name);
        }
        finally { Marshal.FinalReleaseComObject(app); }
    }

    private static string RangeText(dynamic range, int maxRows, int maxCols, int budget)
    {
        int rows = range.Rows.Count, cols = range.Columns.Count;
        // Limitar no COM antes de materializar Value2. Não passar TSV por Clean, que altera espaços e tabulações.
        object? value = range.Resize[Math.Min(rows, maxRows), Math.Min(cols, maxCols)].Value2;
        return GridText(value as object[,] ?? new object?[,] { { value } }, rows, cols, budget);
    }

    internal static string GridText(object?[,] grid, int totalRows, int totalCols, int budget)
    {
        int r0 = grid.GetLowerBound(0), c0 = grid.GetLowerBound(1);
        int rows = grid.GetLength(0), cols = grid.GetLength(1);
        var sb = new StringBuilder($"[Área usada: {totalRows} linhas, {totalCols} colunas. Campos vazios indicam células sem valor.]\n");
        var row = new StringBuilder();
        int included = 0;
        for (int r = 0; r < rows; r++)
        {
            row.Clear();
            for (int c = 0; c < cols; c++)
            {
                if (c > 0) row.Append('\t');
                object? cell = grid[r0 + r, c0 + c];
                if (cell is string text && (text.Length == 0 || text.IndexOfAny(['\t', '\r', '\n', '"']) >= 0
                    || double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)
                    || bool.TryParse(text, out _)))
                    row.Append('"').Append(text.Replace("\"", "\"\"")).Append('"');
                else if (cell is not null) row.Append(Convert.ToString(cell, System.Globalization.CultureInfo.InvariantCulture));
                if (sb.Length + row.Length + 100 > budget) break;
            }
            if (sb.Length + row.Length + 100 > budget) break;
            sb.Append(row).Append('\n');
            included++;
        }
        if (included < totalRows || cols < totalCols)
            sb.Append($"[Texto cortado. {totalRows - included} linhas e {totalCols - cols} colunas não incluídas.]");
        return sb.ToString();
    }

    private static object? Active(string progId)
    {
        if (CLSIDFromProgID(progId, out var clsid) != 0) return null;
        return GetActiveObject(ref clsid, IntPtr.Zero, out var obj) == 0 ? obj : null;
    }

    // ------------------------------------------------------------------ navegadores
    internal static Result? FromBrowser(IntPtr top, string process)
    {
        var uia = (IUIAutomation)new CUIAutomation();
        var root = uia.ElementFromHandle(top);
        if (root is null) return null;
        // Uma página visível e identificável. Documentos concorrentes podem ser outra aba ou painel.
        IUIAutomationElement? doc = null;
        for (int attempt = 0; attempt < 2 && doc is null; attempt++)
        {
            var documents = root.FindAll(TreeScopeSubtree, uia.CreatePropertyCondition(ControlTypeProperty, DocumentControl));
            for (int i = 0; i < (documents?.get_Length() ?? 0); i++)
            {
                var candidate = documents!.GetElement(i);
                if (!Readable(candidate)) continue;
                if (doc is not null) return null;
                doc = candidate;
            }
            if (doc is null && attempt == 0) Thread.Sleep(350);
        }
        if (doc is null) return null;
        string? url = null;
        try
        {
            var condition = uia.CreatePropertyCondition(ControlTypeProperty, EditControl);
            var edits = root.FindAll(TreeScopeSubtree, condition);
            var fields = doc.FindAll(TreeScopeSubtree, condition);
            for (int i = 0; i < (edits?.get_Length() ?? 0); i++)
            {
                var edit = edits!.GetElement(i);
                if (!Readable(edit)) continue;
                if (fields is null || Enumerable.Range(0, fields.get_Length()).Any(j => uia.CompareElements(edit, fields.GetElement(j)))) continue;
                var id = edit.GetCurrentPropertyValue(30011 /* AutomationId */) as string;
                var name = edit.GetCurrentPropertyValue(30005 /* Name */) as string;
                if (!IsAddressBar(id, name) || edit.GetCurrentPattern(ValuePatternId) is not IUIAutomationValuePattern value) continue;
                if (BrowserAddress(id, name, value.get_CurrentValue()) is not { } address) continue;
                if (url is not null) { url = null; break; }
                url = address;
            }
        }
        catch { url = null; }
        string? selection = null, body = null;
        if (doc.GetCurrentPattern(TextPatternId) is IUIAutomationTextPattern text)
        {
            if (Focused(doc)) selection = SelectionOf(text);
            try { body = Clean(text.get_DocumentRange().GetText(MaxBody), MaxBody); } catch { }
        }
        if (selection is null && body is null && url is null) return null;
        return new(selection, url, body, $"Página aberta no navegador ({process}){(url is null ? string.Empty : ": " + url)}", "web");
    }

    // ------------------------------------------------------------------ qualquer app: seleção pelo UI Automation
    public static Result? ReadSelection(IntPtr top, string process)
    {
        try { return FromUia(top, process); }
        catch (Exception ex) { App.Log("Contexto (seleção): " + ex.GetType().Name); return null; }
    }

    private static bool IsAddressBar(string? id, string? name)
        => id is "urlbar-input" or "addressEditBox" or "omnibox" or "address-bar"
            || name is "Address and search bar" or "Barra de endereço e pesquisa" or "Barra de endereços e pesquisa";

    internal static string? BrowserAddress(string? id, string? name, string? value)
        => IsAddressBar(id, name) && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Host.Length > 0 ? value : null;

    internal static bool CanReadSelection(bool focused, bool offscreen, bool password) => focused && !offscreen && !password;
    private static bool Readable(IUIAutomationElement element) =>
        element.GetCurrentPropertyValue(30022 /* IsOffscreen */) is false && element.GetCurrentPropertyValue(30019 /* IsPassword */) is false;
    private static bool Focused(IUIAutomationElement element) => CanReadSelection(
        element.GetCurrentPropertyValue(30008 /* HasKeyboardFocus */) is true,
        element.GetCurrentPropertyValue(30022) is not false, element.GetCurrentPropertyValue(30019) is not false);

    private static Result? FromUia(IntPtr top, string process)
    {
        uint thread = GetWindowThreadProcessId(top, out _);
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (thread == 0 || !GetGUIThreadInfo(thread, ref info) || info.Focus == 0
            || info.Focus != top && !IsChild(top, info.Focus)) return null;
        var uia = (IUIAutomation)new CUIAutomation();
        var focus = uia.ElementFromHandle(info.Focus);
        if (focus is null) return null;
        var focused = focus.FindAll(TreeScopeSubtree, uia.CreatePropertyCondition(30008 /* HasKeyboardFocus */, true));
        if (focused?.get_Length() != 1) return null;
        var element = focused.GetElement(0);
        if (!Focused(element)) return null;
        if (element.GetCurrentPattern(TextPatternId) is IUIAutomationTextPattern text && SelectionOf(text) is { } selection)
            return new(selection, null, null, $"Texto selecionado no aplicativo {process}", "app");
        // Listas e arquivos só no controle em foco. Uma seleção antiga em outro painel não pertence ao pedido.
        var items = element.FindAll(TreeScopeSubtree, uia.CreatePropertyCondition(30079 /* SelectionItemIsSelected */, true));
        if (items is null) return null;
        var names = new List<string>();
        for (int i = 0, count = Math.Min(items.get_Length(), 40); i < count; i++)
        {
            var item = items.GetElement(i);
            if (!Readable(item) || item.GetCurrentPropertyValue(ControlTypeProperty) is not int type || type is not (50007 or 50024 or 50029)) continue;
            if (item.GetCurrentPropertyValue(30005 /* Name */) is string name && !string.IsNullOrWhiteSpace(name))
                names.Add(name.Trim());
        }
        return names.Count == 0 ? null : new(Clean("Itens selecionados:\n• " + string.Join("\n• ", names.Distinct()), MaxSelection),
            null, null, $"Itens selecionados no aplicativo {process}", "app");
    }

    private static string? SelectionOf(IUIAutomationTextPattern text)
    {
        try
        {
            var ranges = text.GetSelection();
            if (ranges is null) return null;
            var sb = new StringBuilder();
            for (int i = 0, n = ranges.get_Length(); i < n && sb.Length < MaxSelection; i++)
                sb.Append(ranges.GetElement(i).GetText(MaxSelection)).Append('\n');
            string s = Clean(sb.ToString(), MaxSelection);
            return s.Length == 0 ? null : s;
        }
        catch { return null; }
    }

    private static string Clean(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        s = s.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\a", string.Empty).Replace("\v", "\n")
             .Replace("￼", string.Empty); // marcador de imagem/objeto embutido
        s = System.Text.RegularExpressions.Regex.Replace(s, @"[ \t]{2,}", " ");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\n\s*\n\s*\n+", "\n\n").Trim();
        return s.Length <= max ? s : s[..max] + "\n… (texto cortado)";
    }

    // ------------------------------------------------------------------ UI Automation (UIAutomationCore.dll, já no Windows)
    // Somente os métodos usados; os anteriores ocupam seus lugares na tabela da interface (ordem do UIAutomationClient.h).
    private const int TreeScopeSubtree = 7, TextPatternId = 10014, ValuePatternId = 10002;
    private const int ControlTypeProperty = 30003, EditControl = 50004, DocumentControl = 50030;

    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")] private class CUIAutomation { }

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        [return: MarshalAs(UnmanagedType.Bool)] bool CompareElements(IUIAutomationElement first, IUIAutomationElement second);
        void CompareRuntimeIds(); void GetRootElement();
        IUIAutomationElement ElementFromHandle(IntPtr hwnd);
        void ElementFromPoint(); void GetFocusedElement(); void GetRootElementBuildCache(); void ElementFromHandleBuildCache();
        void ElementFromPointBuildCache(); void GetFocusedElementBuildCache(); void CreateTreeWalker();
        void get_ControlViewWalker(); void get_ContentViewWalker(); void get_RawViewWalker();
        void get_RawViewCondition(); void get_ControlViewCondition(); void get_ContentViewCondition();
        void CreateCacheRequest(); void CreateTrueCondition(); void CreateFalseCondition();
        IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
    }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition { }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void SetFocus(); void GetRuntimeId();
        IUIAutomationElement? FindFirst(int scope, IUIAutomationCondition condition);
        IUIAutomationElementArray? FindAll(int scope, IUIAutomationCondition condition);
        void FindFirstBuildCache(); void FindAllBuildCache(); void BuildUpdatedCache();
        [return: MarshalAs(UnmanagedType.Struct)] object? GetCurrentPropertyValue(int propertyId);
        void GetCurrentPropertyValueEx(); void GetCachedPropertyValue(); void GetCachedPropertyValueEx();
        void GetCurrentPatternAs(); void GetCachedPatternAs();
        [return: MarshalAs(UnmanagedType.IUnknown)] object? GetCurrentPattern(int patternId);
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        int get_Length();
        IUIAutomationElement GetElement(int index);
    }

    [ComImport, Guid("32eba289-3583-42c9-9c59-3b6d9a1e9b6a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextPattern
    {
        void RangeFromPoint(); void RangeFromChild();
        IUIAutomationTextRangeArray? GetSelection();
        void GetVisibleRanges();
        IUIAutomationTextRange get_DocumentRange();
    }

    [ComImport, Guid("ce4ae76a-e717-4c98-81ea-47371d028eb6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextRangeArray
    {
        int get_Length();
        IUIAutomationTextRange GetElement(int index);
    }

    [ComImport, Guid("a543cc6a-f4ae-494b-8239-c814481187a8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextRange
    {
        void Clone(); void Compare(); void CompareEndpoints(); void ExpandToEnclosingUnit(); void FindAttribute();
        void FindText(); void GetAttributeValue(); void GetBoundingRectangles(); void GetEnclosingElement();
        [return: MarshalAs(UnmanagedType.BStr)] string GetText(int maxLength);
    }

    [ComImport, Guid("a94cd8b1-0844-4cd6-9d2d-640537ab39e9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationValuePattern
    {
        void SetValue();
        [return: MarshalAs(UnmanagedType.BStr)] string get_CurrentValue();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int CaretLeft, CaretTop, CaretRight, CaretBottom;
    }

    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("ole32.dll", CharSet = CharSet.Unicode)] private static extern int CLSIDFromProgID(string progId, out Guid clsid);
    [DllImport("oleaut32.dll")] private static extern int GetActiveObject(ref Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
}

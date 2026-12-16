using System.Runtime.InteropServices;
using System.Text;

namespace WinStatusBar.Core.QuickActions;

public static partial class SelectionActions
{
    // EM_REPLACESEL mantém o histórico de desfazer e os trechos fora da seleção (inclusive no Bloco de Notas).
    private static Selection? Find(QuickTarget t)
    {
        var edits = new List<nint>();
        EnumChildWindows(t.Window, (h, _) =>
        {
            if (IsWindowVisible(h) && IsWindowEnabled(h) && NativeKind(h) != null) edits.Add(h);
            return edits.Count <= 32;
        }, 0);
        if (edits.Count > 32) return null;
        Selection? found = null;
        foreach (nint h in edits)
        {
            if (!ReadNative(t, h, out var selection)) continue;
            if (found != null) return null; // Dois controles com seleção. Não adivinhar qual deles alterar.
            found = selection;
        }
        return found ?? ReadAutomation(t);
    }

    private static bool? NativeKind(nint h)
    {
        var name = new StringBuilder(128);
        GetClassName(h, name, name.Capacity);
        string cls = name.ToString().ToUpperInvariant();
        if (cls == "EDIT" || cls.StartsWith("WINDOWSFORMS10.EDIT.")) return false;
        if (cls.StartsWith("RICHEDIT") || cls.StartsWith("WINDOWSFORMS10.RICHEDIT")) return true;
        return null;
    }

    private const uint WmGetText = 13, WmGetTextLength = 14, EmGetSel = 0xB0,
        EmReplaceSel = 0xC2, EmGetPasswordChar = 0xD2, EmGetLimitText = 0xD5;
    private const int Style = -16, MultiLine = 4, Password = 0x20, FieldReadOnly = 0x800;
    private const uint AbortIfHung = 2, Timeout = 300;

    private static bool SafeField(QuickTarget t, nint h)
        => IsChild(t.Window, h) && IsWindowVisible(h) && IsWindowEnabled(h)
        && GetWindowThreadProcessId(h, out uint pid) != 0 && t.Pid == pid
        && (GetWindowLongPtrW(h, Style) & Password) == 0
        && SendMessageTimeoutW(h, EmGetPasswordChar, 0, 0, AbortIfHung, Timeout, out var mask) != 0 && mask == 0;

    private static string? FieldText(nint h, bool rich)
    {
        if (SendMessageTimeoutW(h, WmGetTextLength, 0, 0, AbortIfHung, Timeout, out var len) == 0
            || len < 1 || len > MaxField) return null;
        var buffer = new StringBuilder((int)len * 2 + 2); // RichEdit pode expandir CR para CRLF.
        if (SendMessageTimeoutW(h, WmGetText, buffer.Capacity, buffer, AbortIfHung, Timeout, out var read) == 0
            || read != buffer.Length) return null;
        return rich ? buffer.ToString().Replace("\r\n", "\r") : buffer.ToString();
    }

    private static bool ReadNative(QuickTarget t, nint h, out Selection? selected)
    {
        selected = null;
        if (NativeKind(h) is not bool rich || !SafeField(t, h)
            || SendMessageTimeoutW(h, EmGetSel, out int start, out int end, AbortIfHung, Timeout, out _) == 0
            || start < 0 || end <= start || end - start > MaxSelection
            || FieldText(h, rich) is not { } field || end > field.Length) return false;
        string text = field[start..end];
        if (!Valid(text)) return false;
        bool editable = (GetWindowLongPtrW(h, Style) & FieldReadOnly) == 0;
        string key = Key(t, $"native:{h}:{end}", field, start, editable);
        selected = new(text, key, editable ? Replace : null);
        return true;

        void Replace(string value)
        {
            string replacement = value.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", rich ? "\r" : "\r\n");
            if ((GetWindowLongPtrW(h, Style) & MultiLine) == 0 && replacement.Contains('\r'))
                throw new InvalidOperationException("O campo aceita apenas uma linha. A seleção foi preservada.");
            string expected = field[..start] + replacement + field[end..];
            if (expected.Length > MaxField || (SendMessageTimeoutW(h, EmGetLimitText, 0, 0, AbortIfHung, Timeout, out var limit) != 0
                && limit > 0 && expected.Length > limit))
                throw new InvalidOperationException("O novo texto não cabe no campo selecionado.");
            if (!SafeField(t, h) || NativeKind(h) != rich || (GetWindowLongPtrW(h, Style) & FieldReadOnly) != 0
                || FieldText(h, rich) != field
                || SendMessageTimeoutW(h, EmGetSel, out int a, out int b, AbortIfHung, Timeout, out _) == 0
                || a != start || b != end) throw Changed();
            if (SendMessageTimeoutW(h, EmReplaceSel, 1, replacement, AbortIfHung, Timeout, out _) == 0
                || !SafeField(t, h) || FieldText(h, rich) != expected)
                throw new InvalidOperationException("O aplicativo não confirmou a substituição. Confira o texto antes de repetir.");
        }
    }

    private delegate bool EnumProc(nint h, nint arg);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint h, EnumProc proc, nint arg);
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint h, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint h, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint h, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint h, uint message, nint w, nint l, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint h, uint message, out int start, out int end, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern nint SendMessageTimeoutW(nint h, uint message, nint w, StringBuilder text, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern nint SendMessageTimeoutW(nint h, uint message, nint w, string text, uint flags, uint timeout, out nint result);
}

using System.Runtime.InteropServices;

namespace WinStatusBar.Core.QuickActions;

public static partial class SelectionActions
{
    private const int TextPattern = 10014, ValuePattern = 10002, TextAvailable = 30040;
    private const int IsPassword = 30019, Enabled = 30010, Offscreen = 30022, ControlType = 30003,
        NativeHandle = 30020, Edit = 50004;

    private static Selection? ReadAutomation(QuickTarget t)
    {
        try
        {
            var automation = (IUIAutomation)new CUIAutomation();
            var fields = automation.ElementFromHandle(t.Window)?.FindAll(7, automation.CreatePropertyCondition(TextAvailable, true));
            if (fields == null) return null;
            Selection? candidate = null;
            int count = Math.Min(fields.get_Length(), 128);
            for (int i = 0; i < count; i++)
            {
                try
                {
                    if (ReadElement(t, fields.GetElement(i)) is not { } selected) continue;
                    // Alguns navegadores expõem simultaneamente a seleção do documento e a do campo interno.
                    if (candidate != null && (candidate.Text != selected.Text || (candidate.Replace != null && selected.Replace != null)))
                        return null;
                    if (candidate == null || selected.Replace != null) candidate = selected;
                }
                catch (COMException) { } // Controle saiu da árvore de acessibilidade.
            }
            return candidate;
        }
        catch (COMException) { return null; }
    }

    private static bool Accessible(IUIAutomationElement element)
        => element.GetCurrentPropertyValue(IsPassword) is false && element.GetCurrentPropertyValue(Offscreen) is false
            && element.GetCurrentPropertyValue(Enabled) is true;

    private static Selection? ReadElement(QuickTarget t, IUIAutomationElement element)
    {
        if (!Accessible(element)) return null;
        if (element.GetCurrentPropertyValue(NativeHandle) is int hwnd && hwnd != 0 && NativeKind(hwnd) != null)
            return null; // Os campos Win32 exigem as verificações nativas, inclusive EM_GETPASSWORDCHAR.
        if (element.GetCurrentPattern(TextPattern) is not IUIAutomationTextPattern pattern
            || pattern.GetSelection() is not { } ranges || ranges.get_Length() != 1) return null;
        string selected = ranges.GetElement(0).GetText(MaxSelection + 1);
        if (!Valid(selected)) return null;

        int[] runtime = element.GetRuntimeId() ?? [];
        string control = "uia:" + string.Join(".", runtime) + ":" + selected.Length;
        Selection read = new(selected, Key(t, control, selected, -1, false), null);

        // ValuePattern só substitui o valor inteiro. Exigir um campo de texto simples e ocorrência única.
        if (runtime.Length == 0 || element.GetCurrentPropertyValue(ControlType) is not Edit
            || element.GetCurrentPattern(ValuePattern) is not IUIAutomationValuePattern field
            || field.get_CurrentIsReadOnly() || field.get_CurrentValue() is not { Length: <= MaxField } current
            || UniqueOffset(current, selected) is not int start) return read;

        return new(selected, Key(t, control, current, start, true), value =>
        {
            string next = current[..start] + value + current[(start + selected.Length)..];
            if (next.Length > MaxField) throw new InvalidOperationException("O texto é maior que o limite do campo.");
            if (!Alive(t) || !Accessible(element) || field.get_CurrentIsReadOnly() || field.get_CurrentValue() != current
                || pattern.GetSelection() is not { } check || check.get_Length() != 1
                || check.GetElement(0).GetText(MaxSelection + 1) != selected) throw Changed();
            field.SetValue(next);
            if (!Accessible(element) || field.get_CurrentValue() != next)
                throw new InvalidOperationException("O aplicativo não confirmou a substituição. Confira o campo antes de repetir.");
        });
    }

    internal static int? UniqueOffset(string current, string selected)
    {
        if (!Valid(selected)) return null;
        int at = current.IndexOf(selected, StringComparison.Ordinal);
        return at >= 0 && at == current.LastIndexOf(selected, StringComparison.Ordinal) ? at : null;
    }

    // Slots do UIAutomationClient.h até os membros usados. O Core não depende do projeto da interface.
    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")] private class CUIAutomation { }

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void CompareElements(); void CompareRuntimeIds(); void GetRootElement();
        IUIAutomationElement ElementFromHandle(IntPtr hwnd);
        void ElementFromPoint(); void GetFocusedElement(); void GetRootElementBuildCache(); void ElementFromHandleBuildCache();
        void ElementFromPointBuildCache(); void GetFocusedElementBuildCache(); void CreateTreeWalker();
        void get_ControlViewWalker(); void get_ContentViewWalker(); void get_RawViewWalker();
        void get_RawViewCondition(); void get_ControlViewCondition(); void get_ContentViewCondition();
        void CreateCacheRequest(); IUIAutomationCondition CreateTrueCondition(); void CreateFalseCondition();
        IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
    }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition { }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void SetFocus(); [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)] int[] GetRuntimeId();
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
        void SetValue([MarshalAs(UnmanagedType.LPWStr)] string value);
        [return: MarshalAs(UnmanagedType.BStr)] string get_CurrentValue();
        [return: MarshalAs(UnmanagedType.Bool)] bool get_CurrentIsReadOnly();
    }
}

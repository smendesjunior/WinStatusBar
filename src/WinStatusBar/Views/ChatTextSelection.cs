using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using L = WinStatusBar.Services.Localization;

namespace WinStatusBar.Views;

/// <summary>O clique duplo e a seleção por arraste continuam nativos. O terceiro clique
/// seleciona a mensagem, mesmo quando o Markdown usa vários controles independentes.</summary>
internal sealed class ChatTextSelection
{
    private readonly FrameworkElement _host;
    private readonly Func<string>? _message;
    private readonly List<Action> _clear = [];
    private Point _position;
    private ulong _time;
    private int _count;
    private bool _pressed;

    public ChatTextSelection(FrameworkElement host, Func<string>? message = null)
    {
        _host = host;
        _message = message;
        host.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Pressed), true);
        host.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Released), true);
        host.PointerCanceled += (_, _) => { _count = 0; _pressed = false; };
        if (message is null) return;
        host.PreviewKeyDown += (_, e) =>
        {
            if (_clear.Count == 0) return;
            if (e.Key is VirtualKey.C or VirtualKey.Insert &&
                (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0)
            {
                e.Handled = true;
                Copy();
            }
            else Clear();
        };
        host.LostFocus += (_, _) => Clear();
        host.Unloaded += (_, _) => Clear();
    }

    private static bool Near(Point a, Point b) =>
        Math.Abs(a.X - b.X) <= GetSystemMetricsForDpi(36, 96) && // SM_CXDOUBLECLK, em DIPs
        Math.Abs(a.Y - b.Y) <= GetSystemMetricsForDpi(37, 96);

    private void Pressed(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(_host);
        _pressed = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && p.Properties.IsLeftButtonPressed;
        if (!_pressed) { _count = 0; return; }
        Clear();
        if (p.Timestamp - _time > GetDoubleClickTime() * 1000UL || !Near(_position, p.Position)) _count = 0;
        _time = p.Timestamp;
        _position = p.Position;
    }

    private void Released(object sender, PointerRoutedEventArgs e)
    {
        if (!_pressed || e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        _pressed = false;
        if (!Near(_position, e.GetCurrentPoint(_host).Position)) { _count = 0; return; }
        if (++_count < 3) return;
        var target = _host is TextBox ? _host : e.OriginalSource as FrameworkElement;
        if (target is not (TextBox or TextBlock { IsTextSelectionEnabled: true } or RichTextBlock { IsTextSelectionEnabled: true })) return;
        // Espere o controle terminar de posicionar o cursor ao soltar o mouse.
        _host.DispatcherQueue.TryEnqueue(() =>
        {
            if (target.IsLoaded && _count >= 3) SelectMessage(target);
        });
    }

    private void SelectMessage(FrameworkElement target)
    {
        if (target is TextBox input) { input.SelectAll(); return; }
        target.Focus(FocusState.Pointer);
        if (target is TextBlock text) text.SelectAll();
        if (target is RichTextBlock rich) rich.SelectAll();
        if (_message is null || string.IsNullOrEmpty(_message())) return;

        // O WinUI só pinta a seleção no controle com foco. Complete os outros trechos
        // sem remontar a resposta, perder a formatação ou deslocar a rolagem.
        foreach (var item in TextParts(_host))
        {
            if (item == target) continue;
            var mark = new TextHighlighter
            {
                Background = target is RichTextBlock anchor ? anchor.SelectionHighlightColor : ((TextBlock)target).SelectionHighlightColor,
                Foreground = new SolidColorBrush((Windows.UI.Color)Application.Current.Resources["SystemColorHighlightTextColor"])
            };
            if (item is RichTextBlock r)
            {
                mark.Ranges.Add(new TextRange { Length = r.ContentEnd.Offset });
                r.TextHighlighters.Add(mark);
                _clear.Add(() => r.TextHighlighters.Remove(mark));
            }
            else if (item is TextBlock t)
            {
                mark.Ranges.Add(new TextRange { Length = t.Text.Length });
                t.TextHighlighters.Add(mark);
                _clear.Add(() => t.TextHighlighters.Remove(mark));
            }
        }
        if (_clear.Count == 0) return;
        var menu = new MenuFlyout();
        var copy = new MenuFlyoutItem { Text = L.T("Copiar") };
        copy.Click += (_, _) => Copy();
        menu.Items.Add(copy);
        if (target is RichTextBlock block)
        {
            var original = block.SelectionFlyout;
            block.SelectionFlyout = menu;
            _clear.Add(() => block.SelectionFlyout = original);
        }
        else if (target is TextBlock label)
        {
            var original = label.SelectionFlyout;
            label.SelectionFlyout = menu;
            _clear.Add(() => label.SelectionFlyout = original);
        }
    }

    private static IEnumerable<FrameworkElement> TextParts(DependencyObject node)
    {
        if (node is RichTextBlock { IsTextSelectionEnabled: true } rich) yield return rich;
        if (node is TextBlock { IsTextSelectionEnabled: true } text) yield return text;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var item in TextParts(VisualTreeHelper.GetChild(node, i))) yield return item;
    }

    private void Copy()
    {
        var data = new DataPackage();
        data.SetText(_message!());
        Clipboard.SetContent(data);
    }

    private void Clear()
    {
        foreach (var remove in _clear) remove();
        _clear.Clear();
    }

    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int metric, uint dpi);
}

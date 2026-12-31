using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Content;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WinStatusBar.Interop;

namespace WinStatusBar.Views;

/// <summary>
/// Cada raiz XAML acompanha a saída em que aparece. As janelas do mesmo monitor compartilham
/// um sinal e a mesma amostra de tempo. Sair de uma tela não muda o ritmo das outras.
/// </summary>
internal static class FrameClock
{
    private static readonly Stopwatch Time = Stopwatch.StartNew();
    [ThreadStatic] private static Dictionary<XamlRoot, WindowFrames>? _windows;
    [ThreadStatic] private static Dictionary<nint, MonitorClock>? _monitors;
    private static readonly ConditionalWeakTable<UIElement, object> Suspended = new();

    /// <summary>Segundos contínuos. Mudar de tela ou perder um quadro não reinicia nem acelera o movimento.</summary>
    public static double Now => Time.Elapsed.TotalSeconds;
    public static double Phase(double t, double seconds) => seconds <= 0 ? 0 : t / seconds - Math.Floor(t / seconds);

    public static void Add(FrameworkElement owner, Action<double> frame, bool chart = false)
    {
        if (owner.XamlRoot is not { } root) return;
        var windows = _windows ??= [];
        if (!windows.TryGetValue(root, out var window)) windows.Add(root, window = new WindowFrames(root));
        if (!window.Frames.TryAdd(frame, (owner, chart))) return;
        window.UpdateVisibility();
        FrameCadence.Dispatch(frame, Now);
    }

    public static void Remove(Action<double> frame)
    {
        if (_windows is null) return;
        foreach (var (root, window) in _windows)
        {
            if (!window.Frames.Remove(frame)) continue;
            if (window.Frames.Count == 0) Detach(root);
            else window.UpdateVisibility();
            return;
        }
    }

    public static void Detach(XamlRoot? root)
    {
        if (root is not null && _windows is not null && _windows.Remove(root, out var window))
            window.Dispose();
    }

    // O DWM pode ocultar o chat ou cobrir a barra sem descarregar o XAML ou mudar IsHostVisible.
    public static void Suspend(FrameworkElement content, bool suspended)
    {
        if (suspended) Suspended.GetOrCreateValue(content);
        else Suspended.Remove(content);
        if (content.XamlRoot is { } root && _windows?.TryGetValue(root, out var window) == true)
            window.Refresh();
    }

    public static void RefreshDisplays()
    {
        if (_windows is null) return;
        // O dispositivo e a resolução podem ser os mesmos depois de uma mudança só de Hz.
        foreach (var window in _windows.Values) window.Disconnect();
        foreach (var window in _windows.Values) window.Refresh();
    }

    private sealed class WindowFrames : IDisposable
    {
        private readonly XamlRoot _root;
        private readonly ContentIslandEnvironment? _environment;
        private Dictionary<UIElement, long> _visibility = [];
        private nint _monitor;
        private MonitorClock? _clock;
        public readonly Dictionary<Action<double>, (FrameworkElement Owner, bool Chart)> Frames = [];
        private Action<double>? _draw, _drawCharts;

        public WindowFrames(XamlRoot root)
        {
            _root = root;
            _environment = root.ContentIslandEnvironment;
            root.Changed += RootChanged;
            if (_environment is not null) _environment.StateChanged += EnvironmentChanged;
        }

        private void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Refresh();

        private void EnvironmentChanged(ContentIslandEnvironment sender, ContentEnvironmentStateChangedEventArgs args)
        {
            if (args.DidDisplayIdChange || args.DidAppWindowIdChange) Refresh();
        }

        public void UpdateVisibility()
        {
            var previous = _visibility;
            _visibility = [];
            Unsubscribe();
            _draw = _drawCharts = null;
            foreach (var (frame, entry) in Frames)
            {
                if (!Visible(entry.Owner, previous)) continue;
                if (entry.Chart) _drawCharts += frame;
                else _draw += frame;
            }
            Subscribe();
            // Um menu pode fechar enquanto a barra continua animada. Liberar seus controles já.
            foreach (var (element, token) in previous)
                element.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
            Refresh();
        }

        // Só ao mudar assinantes ou visibilidade, nunca por quadro.
        private bool Visible(UIElement owner, Dictionary<UIElement, long> previous)
        {
            for (DependencyObject? p = owner; p is not null; p = VisualTreeHelper.GetParent(p))
            {
                if (p is not UIElement element) continue;
                if (!_visibility.ContainsKey(element))
                    _visibility.Add(element, previous.Remove(element, out long token) ? token :
                        element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, OnVisibility));
                if (element.Visibility == Visibility.Collapsed) return false;
            }
            return true;
        }

        private void OnVisibility(DependencyObject sender, DependencyProperty property) => UpdateVisibility();

        public void Refresh()
        {
            if ((_draw is null && _drawCharts is null) || !_root.IsHostVisible || _root.Content is not { } content ||
                Suspended.TryGetValue(content, out _))
            {
                Disconnect();
                return;
            }

            // Durante a desconexão o identificador antigo pode já ter sido invalidado pelo Windows.
            nint monitor = 0;
            try
            {
                if (_environment is not null)
                    monitor = Microsoft.UI.Win32Interop.GetMonitorFromDisplayId(_environment.DisplayId);
            }
            catch (Exception ex) when (ex is COMException or ArgumentException) { }
            if (_clock is not null && _monitor == monitor) return;
            Disconnect();
            _monitor = monitor;
            var monitors = _monitors ??= [];
            if (!monitors.TryGetValue(monitor, out _clock))
            {
                var info = new Win32.MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<Win32.MONITORINFOEX>() };
                string device = monitor != 0 && Win32.GetMonitorInfoW(monitor, ref info) ? info.szDevice : "";
                monitors.Add(monitor, _clock = new MonitorClock(device));
            }
            Subscribe();
        }

        // Delegates imutáveis: o próprio efeito pode se retirar sem copiar uma lista por quadro.
        private void Subscribe()
        {
            if (_clock is null) return;
            _clock.Frame += _draw;
            _clock.ChartFrame += _drawCharts;
        }

        private void Unsubscribe()
        {
            if (_clock is null) return;
            _clock.Frame -= _draw;
            _clock.ChartFrame -= _drawCharts;
        }

        public void Disconnect()
        {
            if (_clock is null) return;
            Unsubscribe();
            if (_clock.Empty)
            {
                _monitors!.Remove(_monitor);
                _clock.Stop();
            }
            _clock = null;
        }

        public void Dispose()
        {
            Disconnect();
            _root.Changed -= RootChanged;
            if (_environment is not null) _environment.StateChanged -= EnvironmentChanged;
            foreach (var (element, token) in _visibility)
                element.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
            _visibility.Clear();
            Frames.Clear();
            _draw = _drawCharts = null;
        }
    }
}

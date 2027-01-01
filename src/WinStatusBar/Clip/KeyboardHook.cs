#nullable disable
using System.Runtime.InteropServices;
using WinStatusBar.Core.Settings;

namespace WinStatusBar.Clip;

/// <summary>
/// Atalho de comando, Win+V (area de transferencia) e Win+. / Win+; (emojis).
/// Hook de teclado de baixo nivel numa thread propria. O Windows remove esses hooks sem avisar
/// (apos suspender, bloquear a tela, ou quando o processo demora a responder, por exemplo numa coleta de lixo
/// do .NET), por isso ele e reinstalado a cada 5 segundos (antes 30: o Win+V ficava ate meio minuto sem funcionar).
/// </summary>
public sealed class KeyboardHook
{
    internal static KeyboardHook Shared { get; } = new();
    internal HotkeyRouter Router { get; } = new();
    internal event Action CommandPressed;
    private KeyboardHook() { }
    private bool started;

    internal Action<string> Pressed { get; set; }   // "clip" ou "emoji"
    Native.HookProc proc;
    IntPtr hook;

    // Diagnóstico: quanto tempo o Windows esperou pelo gancho (do momento da tecla até a chamada).
    int lateKeys, maxLag;
    long lastPauseTicks;

    public void Start()
    {
        // A barra e o histórico iniciam na thread da UI em qualquer ordem, inclusive com o histórico desligado.
        if (started) return;
        var t = new Thread(() =>
        {
            proc = Callback;
            Install();
            lastPauseTicks = GC.GetTotalPauseDuration().Ticks;
            Native.SetTimer(IntPtr.Zero, UIntPtr.Zero, 5000, IntPtr.Zero);
            while (Native.GetMessage(out var m, IntPtr.Zero, 0, 0) > 0)
            {
                if (m.message == 0x0113) { Install(); Report(); continue; } // WM_TIMER
                Native.TranslateMessage(ref m);
                Native.DispatchMessage(ref m);
            }
        }) { IsBackground = true, Name = "WinStatusBar.ClipHook" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        started = true;
    }

    void Install()
    {
        IntPtr novo = Native.SetWindowsHookEx(13, proc, Native.GetModuleHandle("user32"), 0);
        if (novo == IntPtr.Zero) { App.Log("SetWindowsHookEx falhou: " + Marshal.GetLastWin32Error()); return; }
        IntPtr antigo = hook;
        hook = novo;
        if (antigo != IntPtr.Zero) Native.UnhookWindowsHookEx(antigo);
        var foreground = Native.GetForegroundWindow();
        // Sem desktop interativo um zero não comprova que a tecla foi solta.
        bool canRead = foreground != 0 && !Core.Presence.Away;
        Router.Reconcile(key => canRead && Native.GetForegroundWindow() == foreground
            ? Native.GetAsyncKeyState(key) < 0 : null, foreground, Environment.TickCount64);
    }

    void Report()
    {
        int late = Interlocked.Exchange(ref lateKeys, 0), lag = Interlocked.Exchange(ref maxLag, 0);
        long pause = GC.GetTotalPauseDuration().Ticks;
        double pausedMs = TimeSpan.FromTicks(pause - lastPauseTicks).TotalMilliseconds;
        lastPauseTicks = pause;
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        double lastPause = info.PauseDurations.Length > 0 ? info.PauseDurations[0].TotalMilliseconds + (info.PauseDurations.Length > 1 ? info.PauseDurations[1].TotalMilliseconds : 0) : 0;
        if (late > 0 || pausedMs > 150)
            Log.Write($"Diagnóstico do gancho: {late} teclas atrasadas (maior atraso {lag} ms); coletor de lixo parou o processo {pausedMs:N0} ms nos últimos 5 s (última coleta: geração {info.Generation}, {lastPause:N0} ms, {(info.Compacted ? "compactou" : "sem compactar")}, heap {info.HeapSizeBytes / 1048576} MB).");
    }

    IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var kb = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            int lag = Environment.TickCount - (int)kb.time;
            if (lag > 150 && lag < 60000)
            {
                Interlocked.Increment(ref lateKeys);
                if (lag > maxLag) maxLag = lag;
            }
            int vk = (int)kb.vkCode, msg = wParam.ToInt32();
            if ((kb.flags & 0x10) == 0 && !HotkeyRouter.IsModifier(vk) && msg is 0x100 or 0x104 or 0x101 or 0x105)
            {
                bool down = msg is 0x100 or 0x104;
                var mods = HotkeyModifiers.None;
                if (down)
                {
                    if (Native.GetAsyncKeyState(0x11) < 0) mods |= HotkeyModifiers.Ctrl;
                    if (Native.GetAsyncKeyState(0x12) < 0) mods |= HotkeyModifiers.Alt;
                    if ((mods & HotkeyModifiers.Ctrl) != 0 && Native.GetAsyncKeyState(0xA5) < 0) mods |= HotkeyModifiers.AltGr;
                    if (Native.GetAsyncKeyState(0x10) < 0) mods |= HotkeyModifiers.Shift;
                    if (Native.GetAsyncKeyState(0x5B) < 0 || Native.GetAsyncKeyState(0x5C) < 0) mods |= HotkeyModifiers.Win;
                }
                var action = Router.Handle(vk, down, mods,
                    Pressed != null && ClipHost.HandlesWinV, Pressed != null && ClipHost.HandlesEmojiKeys,
                    Router.IsRecording ? Native.GetForegroundWindow() : 0, Environment.TickCount64,
                    previouslyDown: down && Native.GetAsyncKeyState(vk) < 0);
                if (action != HotkeyAction.Pass)
                {
                    if (action == HotkeyAction.Swallow) return (IntPtr)1;
                    if ((mods & (HotkeyModifiers.Win | HotkeyModifiers.Alt)) != 0)
                    {
                        // Impede que soltar o modificador abra o Iniciar ou o menu da janela.
                        Native.keybd_event(0xE8, 0, 0, UIntPtr.Zero);
                        Native.keybd_event(0xE8, 0, 2, UIntPtr.Zero);
                    }
                    if (action == HotkeyAction.Command) CommandPressed?.Invoke();
                    else if (action is HotkeyAction.Clipboard or HotkeyAction.Emoji)
                    {
                        string target = action == HotkeyAction.Clipboard ? "clip" : "emoji";
                        ThreadPool.QueueUserWorkItem(_ => Log.Write($"Atalho {target}: tecla recebida pelo gancho {lag} ms depois de pressionada."));
                        Pressed?.Invoke(target);
                    }
                    return (IntPtr)1;
                }
            }
        }
        return Native.CallNextHookEx(hook, nCode, wParam, lParam);
    }
}

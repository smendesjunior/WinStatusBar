using WinStatusBar.Clip;
using WinStatusBar.Core.Settings;

namespace WinStatusBar.Services;

/// <summary>O atalho da barra e os atalhos do histórico usam um só gancho e uma única decisão por tecla.</summary>
internal sealed class GlobalHotkey
{
    private static KeyboardHook Hook => KeyboardHook.Shared;

    public event Action? Pressed
    {
        add => Hook.CommandPressed += value;
        remove => Hook.CommandPressed -= value;
    }

    public void Start() => Hook.Start();
    public void Set(string? combo) => Hook.Router.Set(combo);
    public void Record(nint owner, long deadline, Action<string?> done) => Hook.Router.Record(owner, deadline, done);
    public void CancelRecording() => Hook.Router.CancelRecording();
    public static string Format(string? combo) => HotkeyRouter.Format(combo);
}

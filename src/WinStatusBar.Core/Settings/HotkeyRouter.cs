using Windows.System;

namespace WinStatusBar.Core.Settings;

[Flags]
public enum HotkeyModifiers { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8, AltGr = 16 }
public enum HotkeyAction { Pass, Swallow, Capture, Command, Clipboard, Emoji }

/// <summary>Usado por um único gancho. Configuração e gravação vêm da UI e são trocadas atomicamente.</summary>
public sealed class HotkeyRouter
{
    private sealed record Shortcut(HotkeyModifiers Mods, int Key);
    private sealed record Recording(nint Owner, long Deadline, Action<string?> Done);
    private volatile Shortcut? _command;
    private Recording? _recording;
    private enum State : byte { Released, Passed, Owned, Uncertain }
    private readonly State[] _keys = new State[256];
    private readonly long[] _lastDown = new long[256];
    private const long RepeatGraceMs = 1250;

    public void Set(string? shortcut) => _command = Parse(shortcut);
    public bool IsRecording => Volatile.Read(ref _recording) is not null;

    public void Record(nint owner, long deadline, Action<string?> done) =>
        Interlocked.Exchange(ref _recording, new Recording(owner, deadline, done));

    public void CancelRecording() => Interlocked.Exchange(ref _recording, null);

    public static bool IsModifier(int vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5;

    /// <summary>Somente na thread do gancho, ao retomar. Uma tecla já abaixada não é uma nova ação.</summary>
    public void Reconcile(Func<int, bool?> held, nint foreground, long now)
    {
        if (Volatile.Read(ref _recording) is { } recording &&
            (foreground != recording.Owner || foreground == 0 || now >= recording.Deadline))
            Interlocked.CompareExchange(ref _recording, null, recording);
        int command = _command?.Key ?? 0;
        for (int vk = 1; vk < _keys.Length; vk++)
        {
            if (_keys[vk] == State.Released && vk != command && vk is not (0x56 or 0xBE or 0xBA or 0xBF)) continue;
            if (held(vk) is not bool pressed) continue;
            // O Windows pode não refletir a tecla consumida no estado assíncrono. Se o gancho
            // acabou de ver uma repetição, um zero isolado ainda não comprova a soltura.
            if (!pressed) _keys[vk] = _keys[vk] is State.Owned or State.Uncertain && _lastDown[vk] != 0 &&
                now - _lastDown[vk] < RepeatGraceMs ? State.Uncertain : State.Released;
            else if (_keys[vk] == State.Released) _keys[vk] = State.Passed;
            else if (_keys[vk] == State.Uncertain) _keys[vk] = State.Owned;
        }
    }

    public HotkeyAction Handle(int vk, bool down, HotkeyModifiers mods, bool clipboard, bool emoji,
        nint foreground = 0, long now = 0, bool previouslyDown = false)
    {
        if (vk is <= 0 or >= 256 || IsModifier(vk)) return HotkeyAction.Pass;
        // A decisão da primeira borda vale para todas as repetições e o key-up desta tecla,
        // mesmo após soltar Win/Alt ou alterar o atalho nas configurações.
        var state = _keys[vk];
        if (state == State.Uncertain && down && !previouslyDown && now - _lastDown[vk] >= RepeatGraceMs)
            state = State.Released;
        if (down) _lastDown[vk] = now;
        if (!down || state != State.Released)
        {
            if (!down) _keys[vk] = State.Released;
            return state is State.Owned or State.Uncertain ? HotkeyAction.Swallow : HotkeyAction.Pass;
        }
        _keys[vk] = State.Passed;
        if (previouslyDown) return HotkeyAction.Pass;
        if (Volatile.Read(ref _recording) is { } request &&
            ReferenceEquals(Interlocked.CompareExchange(ref _recording, null, request), request))
        {
            if (foreground == 0 || request.Owner != foreground || now >= request.Deadline) return HotkeyAction.Pass;
            // Tab continua navegando, Alt+Tab continua trocando de janela.
            if (vk == 0x09) { request.Done(null); return HotkeyAction.Pass; }
            _keys[vk] = State.Owned;
            request.Done(vk == 0x1B && mods == HotkeyModifiers.None ? null : Format(mods, vk));
            return HotkeyAction.Capture;
        }
        var action = (mods, vk) switch
        {
            (HotkeyModifiers.Win, 0x56) => clipboard ? HotkeyAction.Clipboard : HotkeyAction.Pass,
            (HotkeyModifiers.Win, 0xBE or 0xBA or 0xBF) => emoji ? HotkeyAction.Emoji : HotkeyAction.Pass,
            _ when _command is { } cmd && cmd.Key == vk && cmd.Mods == mods => HotkeyAction.Command,
            _ => HotkeyAction.Pass
        };
        if (action != HotkeyAction.Pass) _keys[vk] = State.Owned;
        return action;
    }

    public static string Format(string? combo) => Parse(combo) is { } c ? Format(c.Mods, c.Key) : "";

    private static bool Allowed(HotkeyModifiers mods, int key)
    {
        // AltGr aparece como Ctrl + Alt direito em diversos layouts de teclado.
        if (mods.HasFlag(HotkeyModifiers.AltGr) || (key == 0x2E && mods == (HotkeyModifiers.Ctrl | HotkeyModifiers.Alt))) return false;
        // Uma letra, dígito ou espaço (mesmo com Shift) faz parte da digitação. F1–F24 podem ser usadas sozinhas.
        if (key is >= 0x70 and <= 0x87) return key != 0x73 || !mods.HasFlag(HotkeyModifiers.Alt); // Alt+F4
        if (mods is HotkeyModifiers.None or HotkeyModifiers.Shift) return false;
        if (mods == HotkeyModifiers.Win && key is 0x56 or 0x4C or 0xBE or 0xBA or 0xBF) return false;
        return key is 0x20 or >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A or >= 0x60 and <= 0x6F
            or >= 0x21 and <= 0x28 or 0x2D or 0x2E;
    }

    private static string Format(HotkeyModifiers mods, int vk)
    {
        if (!Allowed(mods, vk)) return "";
        return (mods.HasFlag(HotkeyModifiers.Ctrl) ? "Ctrl+" : "") + (mods.HasFlag(HotkeyModifiers.Alt) ? "Alt+" : "")
            + (mods.HasFlag(HotkeyModifiers.Shift) ? "Shift+" : "") + (mods.HasFlag(HotkeyModifiers.Win) ? "Win+" : "")
            + ((VirtualKey)vk).ToString();
    }

    private static Shortcut? Parse(string? combo)
    {
        if (string.IsNullOrWhiteSpace(combo)) return null;
        var parts = combo.Split('+', StringSplitOptions.TrimEntries);
        var mods = HotkeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            var mod = part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => HotkeyModifiers.Ctrl, "alt" => HotkeyModifiers.Alt,
                "shift" => HotkeyModifiers.Shift, "win" or "windows" => HotkeyModifiers.Win, _ => HotkeyModifiers.None
            };
            if (mod == HotkeyModifiers.None || mods.HasFlag(mod)) return null;
            mods |= mod;
        }
        if (parts[^1].Contains(',') || !Enum.TryParse<VirtualKey>(parts[^1], true, out var key)
            || !Enum.IsDefined(key) || !Allowed(mods, (int)key)) return null;
        return new(mods, (int)key);
    }
}

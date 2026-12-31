using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WinStatusBar.Services;

/// <summary>Atalho configurado pela pessoa no app oficial. Na dúvida, a voz fica para o botão do próprio app.</summary>
internal static class VoiceShortcut
{
    internal readonly record struct Target(nint Window, uint Process, string Package, string Name)
    {
        public bool Matches(bool chatGpt) => Window != 0 && Process != 0 && (chatGpt
            ? Package.Equals("OpenAI.Codex_2p2nqsd0c76g0", StringComparison.OrdinalIgnoreCase)
                && (Name.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase) || Name.Equals("Codex", StringComparison.OrdinalIgnoreCase))
            : Package.Equals("AnthropicPBC.Claude_fnn82j28hfe8t", StringComparison.OrdinalIgnoreCase)
                && Name.Equals("Claude", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsForeground(bool chatGpt) => Foreground() is { } current && current.Matches(chatGpt);

    public static async Task<bool> SendWhenReadyAsync(bool chatGpt, string shortcut, Func<bool> stillRequested)
    {
        if (Keys(shortcut) is null) return false;
        long deadline = Environment.TickCount64 + 4000;
        while (stillRequested() && Environment.TickCount64 < deadline)
        {
            if (Foreground() is { } expected && expected.Matches(chatGpt))
            {
                // A primeira janela do processo pode ser transitória. Se o foco sair dela, não tente de novo.
                await Task.Delay(100);
                return stillRequested() && Environment.TickCount64 < deadline &&
                    TrySend(chatGpt, shortcut, expected, Foreground, IsHeld, keys => SendBatch(expected, keys));
            }
            await Task.Delay(100);
        }
        return false;
    }

    internal static bool TrySend(bool chatGpt, string shortcut, Target expected,
        Func<Target?> foreground, Func<int, bool> held, Func<ushort[], bool> send)
    {
        if (!expected.Matches(chatGpt) || Keys(shortcut) is not { } keys) return false;
        // Nunca solte uma tecla física. O HWND, o PID, a família do pacote e a imagem precisam continuar os mesmos.
        return foreground() == expected && !AlreadyPressed(keys[^1], held) && send(keys);
    }

    private static Target? Foreground()
    {
        nint window = GetForegroundWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out uint pid) == 0 || pid == 0) return null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            string name = process.ProcessName;
            if (name.ToLowerInvariant() is not ("chatgpt" or "codex" or "claude")) return null;
            uint length = 128;
            var family = new StringBuilder((int)length);
            if (GetPackageFamilyName(process.SafeHandle, ref length, family) != 0 || process.HasExited) return null;
            if (GetWindowThreadProcessId(window, out var current) == 0 || current != pid || GetForegroundWindow() != window) return null;
            return new(window, pid, family.ToString(), name);
        }
        catch (Exception) { return null; } // Processo encerrado ou identidade inacessível.
    }

    private static ushort[]? Keys(string shortcut)
    {
        string[] parts = shortcut.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length is < 2 or > 4) return null;
        var keys = new List<ushort>();
        foreach (string part in parts[..^1])
        {
            ushort key = part.ToLowerInvariant() switch { "ctrl" or "control" => 0x11, "alt" => 0x12, "shift" => 0x10, _ => 0 };
            if (key == 0 || keys.Contains(key)) return null;
            keys.Add(key);
        }
        string last = parts[^1].ToUpperInvariant();
        ushort vk = last == "SPACE" ? (ushort)0x20 : last.Length == 1 && char.IsAsciiLetterOrDigit(last[0]) ? last[0]
            : last.StartsWith('F') && int.TryParse(last[1..], out int f) && f is >= 1 and <= 24 && last == $"F{f}"
                ? (ushort)(0x70 + f - 1) : (ushort)0;
        if (vk == 0 || (vk == 0x73 && keys.Contains(0x12))) return null;
        keys.Add(vk);
        return keys.ToArray();
    }

    private static bool IsHeld(int key) => GetAsyncKeyState(key) < 0;
    private static bool AlreadyPressed(int key, Func<int, bool> held) =>
        held(0x10) || held(0x11) || held(0x12) || held(0x5B) || held(0x5C) || held(key);

    private static bool SendBatch(Target expected, ushort[] keys)
    {
        // Um lote, sem espera entre modificadores, tecla e liberações. Falha parcial não é repetida.
        var inputs = new Input[keys.Length * 2];
        for (int i = 0; i < keys.Length; i++)
        {
            inputs[i] = new Input { Type = 1, Key = new() { Vk = keys[i] } };
            inputs[^(i + 1)] = new Input { Type = 1, Key = new() { Vk = keys[i], Flags = 2 } };
        }
        int size = Marshal.SizeOf<Input>();
        if (AlreadyPressed(keys[^1], IsHeld) || GetWindowThreadProcessId(expected.Window, out uint pid) == 0 ||
            pid != expected.Process || GetForegroundWindow() != expected.Window) return false;
        return SendInput((uint)inputs.Length, inputs, size) == inputs.Length;
    }

    /// <summary>Formata a combinação capturada no campo de configurações.</summary>
    public static string? Format(bool ctrl, bool alt, bool shift, int virtualKey)
    {
        string? key = virtualKey == 0x20 ? "Space"
            : virtualKey is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A ? ((char)virtualKey).ToString()
            : virtualKey is >= 0x70 and <= 0x87 ? "F" + (virtualKey - 0x70 + 1)
            : null;
        if (key is null || !(ctrl || alt || shift) || (alt && virtualKey == 0x73)) return null;
        return (ctrl ? "Ctrl+" : "") + (alt ? "Alt+" : "") + (shift ? "Shift+" : "") + key;
    }

    [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput { public ushort Vk, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Explicit)] private struct InputData
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Input
    {
        public uint Type;
        public InputData Data;
        public KeyboardInput Key { set => Data.Keyboard = value; }
    }
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFamilyName(Microsoft.Win32.SafeHandles.SafeProcessHandle process, ref uint length, StringBuilder family);
}

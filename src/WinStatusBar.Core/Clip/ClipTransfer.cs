using System.Buffers.Binary;
using System.Security.Cryptography;

namespace WinStatusBar.Core.Clip;

/// <summary>O Windows pode reutilizar tanto um HWND quanto um PID.</summary>
public readonly record struct ClipWindowId(nint Handle, uint Pid, long Started)
{
    public bool Known => Handle != 0 && Pid != 0 && Started != 0;
}

public readonly record struct ClipStamp(uint Sequence, ClipWindowId Owner)
{
    public bool Matches(ClipStamp other) => Sequence != 0 && this == other;
}

public readonly record struct ClipSend(long Session, ClipWindowId Target, ClipStamp? Copy = null)
{
    public bool CanSend(long session, ClipWindowId foreground, ClipStamp current = default)
        => session == Session && Target.Known && Target == foreground && (Copy is null || Copy.Value.Matches(current));

    public static bool Complete(uint accepted, int requested) => requested > 0 && accepted == requested;
}

public static class ClipCapture
{
    public static bool Allowed(string? process, string[] ignored)
        => ignored.Length == 0 || (!string.IsNullOrWhiteSpace(process) && !ignored.Any(n =>
            process.Equals(n, StringComparison.OrdinalIgnoreCase) ||
            process.Equals(Path.GetFileNameWithoutExtension(n), StringComparison.OrdinalIgnoreCase)));

    public static bool CanSave(long epoch, long current, bool enabled, bool paused, ClipStamp? expected = null, ClipStamp actual = default)
        => epoch == current && enabled && !paused && (expected == null || expected.Value.Matches(actual));

    public static bool IncludesHistory(ReadOnlySpan<byte> bytes)
        => bytes.Length == 4 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 1;

    // Mesmo sem limite nas preferências, evitar alocações sem teto na thread de captura.
    public static bool AcceptsBytes(ulong size, int maxMb)
        => size is > 0 and <= 64UL * 1048576 && (maxMb <= 0 || size <= (ulong)maxMb * 1048576);

    public static bool AcceptsPixels(uint width, uint height)
        => width is > 0 and <= 16384 && height is > 0 and <= 16384 && (ulong)width * height <= 32UL * 1024 * 1024;

    // Não reutilizar o hash dos registros antigos: ele ignorava HTML e RTF até quando existiam.
    public static string TextHash(string text, string? html, string? rtf)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var value in new[] { text, html, rtf })
        {
            hash.AppendData(BitConverter.GetBytes(value?.Length ?? -1));
            if (value != null) hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(value.AsSpan()));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

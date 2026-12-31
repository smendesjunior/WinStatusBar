using System.Text;

namespace WinStatusBar.Core.Ai.Antigravity;

/// <summary>Drena o produtor após o limite, sem aceitar JSON ou painéis parciais.</summary>
internal sealed class BoundedCapture(int maxChars = 1024 * 1024)
{
    private readonly StringBuilder _text = new();
    private long _position;
    public long Position { get { lock (_text) return _position; } }
    public bool Truncated => Position > maxChars;
    internal int RetainedChars { get { lock (_text) return _text.Length; } }

    public void Append(ReadOnlySpan<char> chars)
    {
        lock (_text)
        {
            _position += chars.Length;
            if (_position <= maxChars) _text.Append(chars);
            else if (_text.Length > 0) _text.Clear();
        }
    }

    public string? ReadFrom(long offset)
    {
        lock (_text)
        {
            if (offset < 0 || offset > _position || _position > maxChars) return null;
            return _text.ToString((int)offset, _text.Length - (int)offset);
        }
    }

    public static async Task<string?> DrainAsync(TextReader reader, CancellationToken ct, int maxChars = 512 * 1024)
    {
        var capture = new BoundedCapture(maxChars);
        char[] buffer = new char[8192];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0) capture.Append(buffer.AsSpan(0, read));
        return capture.ReadFrom(0);
    }
}

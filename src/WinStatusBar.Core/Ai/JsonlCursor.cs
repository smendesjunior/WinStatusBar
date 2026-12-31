using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace WinStatusBar.Core.Ai;

/// <summary>O mesmo caminho pode apontar para um arquivo novo. Confere também o início e a fronteira
/// já lida para reconhecer truncamento seguido de regravação no mesmo identificador de arquivo.</summary>
internal sealed record JsonlPosition(long Offset, DateTime WriteUtc, ulong Volume, ulong FileId, string Sample)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoByHandle
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoByHandle info);

    public static JsonlPosition Capture(FileStream file, long offset)
    {
        var handle = file.SafeFileHandle;
        ulong volume = 0, id = 0;
        if (OperatingSystem.IsWindows() && GetFileInformationByHandle(handle, out var info))
        {
            volume = info.Volume;
            id = ((ulong)info.IndexHigh << 32) | info.IndexLow;
        }
        Span<byte> sample = stackalloc byte[(int)Math.Min(offset, 2048)];
        int prefix = Math.Min(sample.Length, 1024);
        ReadAt(handle, sample[..prefix], 0);
        ReadAt(handle, sample[prefix..], offset - (sample.Length - prefix));
        return new(offset, File.GetLastWriteTimeUtc(handle), volume, id, Convert.ToHexString(SHA256.HashData(sample)));
    }

    private static void ReadAt(SafeFileHandle handle, Span<byte> target, long offset)
    {
        while (!target.IsEmpty)
        {
            int n = RandomAccess.Read(handle, target, offset);
            if (n == 0) throw new EndOfStreamException();
            target = target[n..];
            offset += n;
        }
    }

    public bool Matches(FileStream file)
    {
        long length = file.Length;
        if (length < Offset) return false;
        var current = Capture(file, Offset);
        return Volume == current.Volume && FileId == current.FileId && Sample == current.Sample
            && (length > Offset || WriteUtc == current.WriteUtc);
    }
}

/// <summary>Leitura incremental por bytes. Uma linha grande demais é descartada até o próximo LF,
/// mesmo se a gravação ainda estiver em curso. A memória da linha não fica retida após a leitura.</summary>
internal sealed class JsonlCursor(JsonlPosition? position = null)
{
    private const int MaxLineBytes = 2 * 1024 * 1024;
    private byte[] _pending = [];
    private int _size;
    private bool _skipping;

    public JsonlPosition? Position { get; private set; } = position;
    public long CompleteOffset { get; private set; } = position?.Offset ?? 0;

    public long Read(FileStream file, Action<ReadOnlyMemory<byte>> onLine, Action? onSkipped = null)
    {
        long start = Position?.Offset ?? 0, end = file.Length;
        if (start == end) return 0;
        var stamp = JsonlPosition.Capture(file, end);
        file.Position = start;
        var block = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            long pos = start;
            while (pos < end)
            {
                int count = (int)Math.Min(block.Length, end - pos);
                file.ReadExactly(block, 0, count);
                int from = 0;
                while (from < count)
                {
                    int lf = Array.IndexOf(block, (byte)'\n', from, count - from);
                    int size = (lf < 0 ? count : lf) - from;
                    if (!_skipping && _size + size > MaxLineBytes)
                    {
                        _pending = [];
                        _size = 0;
                        _skipping = true;
                        onSkipped?.Invoke();
                    }
                    if (!_skipping)
                    {
                        if (_size + size > _pending.Length)
                            Array.Resize(ref _pending, Math.Min(MaxLineBytes, Math.Max(_size + size, _pending.Length * 2)));
                        block.AsSpan(from, size).CopyTo(_pending.AsSpan(_size));
                        _size += size;
                    }
                    if (lf < 0) break;
                    if (!_skipping)
                    {
                        while (_size > 0 && _pending[_size - 1] == (byte)'\r') _size--;
                        if (_size > 0) onLine(_pending.AsMemory(0, _size));
                    }
                    from = lf + 1;
                    CompleteOffset = pos + from;
                    _size = 0;
                    _skipping = false;
                }
                pos += count;
            }
            if (_size == 0) _pending = [];
            else if (_pending.Length > 64 * 1024 && _pending.Length > _size * 2) Array.Resize(ref _pending, _size);
            Position = stamp;
            return end - start;
        }
        finally { ArrayPool<byte>.Shared.Return(block); }
    }
}

using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using WinStatusBar.Core.Ai;

namespace WinStatusBar.ExecutorExpansion;

internal interface IPasteBoard
{
    uint Sequence { get; }
    bool Owned { get; }
    void WithLock(Action operation);
    void Capture();
    void Place();
    void Restore();
}

internal static class PasteGuard
{
    // Captura e gravação, envio e restauração são transações curtas sob OpenClipboard no mesmo STA.
    // O destinatário precisa da área liberada para processar a mensagem. Nunca segurar o lock na espera.
    internal static (bool Sent, bool Restored) Run(IPasteBoard board, Action send, Action settle, CancellationToken ct)
    {
        uint placed = 0;
        bool sent = false, restored = false;
        bool StillOurs() => placed != 0 && board.Owned && board.Sequence == placed;
        try
        {
            board.WithLock(() =>
            {
                ct.ThrowIfCancellationRequested();
                uint before = board.Sequence;
                if (before == 0) return;
                board.Capture();
                ct.ThrowIfCancellationRequested();
                if (board.Sequence != before) return;
                try { board.Place(); }
                catch
                {
                    if (board.Owned) board.Restore();
                    throw;
                }
                if (!board.Owned) return;
                placed = board.Sequence;
                if (placed == 0) board.Restore();
            });
            if (placed == 0) return (false, false);
            board.WithLock(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (!StillOurs()) return;
                send();
                sent = true;
            });
            if (sent) settle();
        }
        finally
        {
            if (placed != 0)
                board.WithLock(() =>
                {
                    if (!StillOurs()) return;
                    board.Restore();
                    restored = true;
                });
        }
        return (sent, restored);
    }
}

/// <summary>Guarda os formatos nativos antes de EmptyClipboard. Não converte a área anterior para texto.</summary>
internal sealed class ClipboardPreservation : IPasteBoard, IDisposable
{
    private readonly NativeWindow owner = new();
    private readonly List<(uint Format, nint Handle)> snapshot = [];
    private readonly uint format;
    private nint payload;
    public uint Sequence => GetClipboardSequenceNumber();
    public bool Owned => owner.Handle != 0 && GetClipboardOwner() == owner.Handle;

    internal ClipboardPreservation(DesktopActionRequest request)
    {
        var (kind, bytes) = Encode(request);
        format = kind;
        owner.CreateHandle(new CreateParams { Parent = -3 }); // HWND_MESSAGE privado, nunca uma janela de terceiros.
        try
        {
            payload = GlobalAlloc(2, (nuint)bytes.Length);
            nint address = GlobalLock(payload);
            if (address == 0) throw new IOException("Não foi possível preparar a colagem.");
            try { Marshal.Copy(bytes, 0, address, bytes.Length); }
            finally { GlobalUnlock(payload); }
        }
        catch { Dispose(); throw; }
    }

    private static (uint Format, byte[] Data) Encode(DesktopActionRequest request)
    {
        if (request.Paths is { Length: > 0 } paths)
        {
            if (request.Text is not null || request.Format is not null ||
                paths.Any(p => !Path.IsPathFullyQualified(p) || !Path.Exists(p))) throw new ArgumentException();
            // DROPFILES, lista Unicode terminada por dois NULs.
            byte[] names = Encoding.Unicode.GetBytes(string.Join('\0', paths) + "\0\0");
            var data = new byte[20 + names.Length];
            BinaryPrimitives.WriteInt32LittleEndian(data, 20);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), 1);
            names.CopyTo(data, 20);
            return (15, data);
        }
        if (request.Format == "image")
        {
            if (request.Text is not null || request.Path is null || !Path.IsPathFullyQualified(request.Path))
                throw new ArgumentException();
            using var image = Image.FromFile(request.Path);
            if ((long)image.Width * image.Height > 50_000_000) throw new ArgumentException();
            using var bitmap = new Bitmap(image);
            using var bmp = new MemoryStream();
            bitmap.Save(bmp, ImageFormat.Bmp);
            return (8, bmp.GetBuffer().AsSpan(14, checked((int)bmp.Length) - 14).ToArray()); // CF_DIB sem BITMAPFILEHEADER
        }
        if (request.Format is not (null or "text") || string.IsNullOrEmpty(request.Text) || request.Text.Contains('\0'))
            throw new ArgumentException();
        return (13, Encoding.Unicode.GetBytes(request.Text + '\0'));
    }

    public void WithLock(Action operation)
    {
        for (int n = 0; !OpenClipboard(owner.Handle); n++)
        {
            if (n >= 8) throw new IOException("A área de transferência está em uso.");
            Thread.Sleep(25);
        }
        try { operation(); }
        finally { CloseClipboard(); }
    }

    public void Capture()
    {
        uint kind = 0;
        ulong size = 0;
        while ((kind = EnumClipboardFormats(kind)) != 0)
        {
            // Formatos privados, dependentes do proprietário ou metafiles não podem ser restaurados como HGLOBAL.
            if (kind is 3 or 14 or >= 0x80 and <= 0x3ff || snapshot.Count >= 128) throw new InvalidOperationException();
            nint data = GetClipboardData(kind);
            if (data == 0) throw new InvalidOperationException();
            if (kind is not (2 or 9))
            {
                nuint length = GlobalSize(data);
                if (length == 0 || (size += length) > 256 * 1024 * 1024) throw new InvalidOperationException();
            }
            nint copy = OleDuplicateData(data, (ushort)kind, 2);
            if (copy == 0) throw new InvalidOperationException();
            snapshot.Add((kind, copy));
        }
        if (Marshal.GetLastPInvokeError() != 0) throw new InvalidOperationException();
    }

    public void Place()
    {
        if (!EmptyClipboard() || SetClipboardData(format, payload) == 0) throw new IOException("Falha ao preparar a colagem.");
        payload = 0; // agora pertence ao Windows
    }

    public void Restore()
    {
        if (!EmptyClipboard()) throw new IOException();
        bool missing = false;
        for (int i = 0; i < snapshot.Count; i++)
        {
            var (kind, handle) = snapshot[i];
            if (SetClipboardData(kind, handle) == 0) missing = true;
            else snapshot[i] = (kind, 0);
        }
        if (missing) throw new IOException("Nem todos os formatos anteriores puderam ser restaurados.");
    }

    public void Dispose()
    {
        if (payload != 0) GlobalFree(payload);
        foreach (var (kind, handle) in snapshot)
            if (handle != 0)
            {
                if (kind is 2 or 9) DeleteObject(handle);
                else GlobalFree(handle);
            }
        if (owner.Handle != 0) owner.DestroyHandle();
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint handle);
    [DllImport("ole32.dll")] private static extern nint OleDuplicateData(nint source, ushort format, uint flags);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint handle);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint handle);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}

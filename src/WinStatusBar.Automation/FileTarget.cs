using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using WinStatusBar.Core.Ai;

namespace WinStatusBar.Automation;

/// <summary>O destino autorizado antes do trabalho. Nada é reciclado antes da confirmação da nova saída.</summary>
internal sealed class FileTarget
{
    private readonly string _path;
    private readonly bool _directory;
    private readonly VersionStamp? _expected;
    internal bool Replaces => _expected is not null;

    private FileTarget(string path, bool directory, VersionStamp? expected)
        => (_path, _directory, _expected) = (path, directory, expected);

    public static FileTarget Prepare(string path, bool overwrite, bool directory)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string parent = Path.GetDirectoryName(path) ?? throw new IOException("O destino não pode ser a raiz.");
        CheckAncestors(parent);
        VersionStamp? expected = null;
        if (Path.Exists(path))
        {
            if (!overwrite || directory != Directory.Exists(path))
                throw new IOException("O destino já existe ou tem outro tipo. Nenhum item foi substituído.");
            CheckLink(path);
            using var handle = Open(path, 0, FileShare.ReadWrite | FileShare.Delete);
            expected = Identity.Read(handle);
        }
        return new(path, directory, expected);
    }

    internal static void CheckSeparation(string from, string to)
    {
        string a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(from));
        string b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(to));
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase) || DesktopSafety.IsInside(b, a) || DesktopSafety.IsInside(a, b))
            throw new IOException("Origem e destino devem ser itens separados, sem conter um ao outro.");
    }

    private static void CheckAncestors(string path)
    {
        for (var dir = new DirectoryInfo(path); dir is not null; dir = dir.Parent)
            if (dir.Exists) CheckLink(dir.FullName);
    }

    // Arquivos sob demanda do OneDrive também têm ReparsePoint. Não confundir placeholders com links e junções.
    private static void CheckLink(string path)
    {
        var attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReparsePoint) == 0) return;
        FileSystemInfo info = (attrs & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
        if (info.LinkTarget is not null) throw new IOException("A operação não segue links nem junções: " + path);
    }

    public string NewStage()
    {
        string folder = Path.GetDirectoryName(_path)!;
        CheckAncestors(folder);
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, ".wsb-" + Guid.NewGuid().ToString("N") + ".part" + Path.GetExtension(_path));
    }

    public void Write(string text, Action<string> recycle, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string stage = NewStage();
        bool created = false;
        try
        {
            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var writer = new StreamWriter(stream, new UTF8Encoding(true));
                writer.Write(text);
            }
            Commit(() => { File.Move(stage, _path, false); created = false; }, recycle, ct);
        }
        finally { if (created) RemoveStage(stage); }
    }

    public void CopyFrom(string source, Action<string> recycle, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        CheckSeparation(source, _path);
        CheckAncestors(Path.GetDirectoryName(Path.GetFullPath(source))!);
        CheckLink(source);
        string stage = NewStage();
        bool created = false;
        if (Path.Exists(stage)) throw new IOException("O local temporário já está em uso.");
        try
        {
            if (_directory)
            {
                Directory.CreateDirectory(stage);
                created = true;
                CopyTree(source, stage, ct);
                Commit(() => { Directory.Move(stage, _path); created = false; }, recycle, ct);
            }
            else
            {
                CopyOne(source, stage, ct);
                created = true;
                Commit(() => { File.Move(stage, _path, false); created = false; }, recycle, ct);
            }
        }
        finally { if (created) RemoveStage(stage); }
    }

    public static void RemoveStage(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void CopyTree(string from, string to, CancellationToken ct)
    {
        var pending = new Stack<(string Source, string Target)>();
        pending.Push((from, to));
        while (pending.TryPop(out var pair))
        {
            ct.ThrowIfCancellationRequested();
            CheckLink(pair.Source);
            Directory.CreateDirectory(pair.Target);
            foreach (var item in new DirectoryInfo(pair.Source).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                CheckLink(item.FullName);
                string target = Path.Combine(pair.Target, item.Name);
                if (item is DirectoryInfo) pending.Push((item.FullName, target));
                else CopyOne(item.FullName, target, ct);
            }
        }
    }

    private static void CopyOne(string from, string to, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // A cópia nativa conserva a data e os fluxos NTFS (inclusive a marca de origem da internet).
        using var source = File.Open(from, FileMode.Open, FileAccess.Read, FileShare.Read);
        const uint failIfExists = 1, cancel = 1, proceed = 0;
        if (!CopyFileExW(from, to, (_, _, _, _, _, _, _, _, _) =>
            ct.IsCancellationRequested ? cancel : proceed, IntPtr.Zero, IntPtr.Zero, failIfExists))
        {
            int error = Marshal.GetLastWin32Error();
            ct.ThrowIfCancellationRequested();
            throw new IOException("Não foi possível copiar o arquivo.", new System.ComponentModel.Win32Exception(error));
        }
        if (new FileInfo(to).Length != source.Length) throw new IOException("A cópia ficou incompleta.");
    }

    private delegate uint CopyProgress(long total, long transferred, long streamSize, long streamTransferred,
        uint stream, uint reason, IntPtr source, IntPtr destination, IntPtr context);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CopyFileExW(string from, string to, CopyProgress progress, IntPtr data, IntPtr cancel, uint flags);

    public void Commit(Action place, Action<string> recycle, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string parent = Path.GetDirectoryName(_path)!;
        CheckAncestors(parent);
        Directory.CreateDirectory(parent);
        if (_expected is null)
        {
            if (Path.Exists(_path)) throw new IOException("O destino surgiu após a confirmação. Nada foi substituído.");
            place(); // File.Move/Directory.Move sem substituição, inclusive se o nome surgir entre a verificação e a ação.
            return;
        }

        string backup = Path.Combine(parent, ".wsb-" + Guid.NewGuid().ToString("N") + ".previous");
        using (var original = Open(_path, DeleteAccess, FileShare.Read))
        {
            if (Identity.Read(original) != _expected)
                throw new IOException("O destino mudou após a confirmação. Revise antes de substituir.");
            ct.ThrowIfCancellationRequested();
            Rename(original, backup);
            try
            {
                place();
                if (!(_directory ? Directory.Exists(_path) : File.Exists(_path)))
                    throw new IOException("O novo destino não foi confirmado.");
            }
            catch (Exception e)
            {
                try { Rename(original, _path); }
                catch (IOException) { throw new Uncertain($"Substituição incompleta. A versão anterior está em {backup}.", e); }
                throw;
            }
        }
        try
        {
            using (var prior = Open(backup, 0, FileShare.ReadWrite | FileShare.Delete))
                if (Identity.Read(prior) != _expected) throw new IOException("Cópia de segurança alterada.");
            recycle(backup);
        }
        catch (Exception e)
        {
            throw new Uncertain($"Destino atualizado. Confira a versão anterior em {backup} antes de repetir.", e);
        }
    }

    internal sealed class Uncertain(string message, Exception cause) : IOException(message, cause);

    private readonly record struct VersionStamp(uint Volume, uint IndexHigh, uint IndexLow,
        uint SizeHigh, uint SizeLow, uint TimeHigh, uint TimeLow);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Identity
    {
        private readonly uint attributes;
        private readonly FileTime created, accessed, written;
        private readonly uint volume, sizeHigh, sizeLow, links, indexHigh, indexLow;
        [StructLayout(LayoutKind.Sequential)]
        private readonly record struct FileTime(uint Low, uint High);

        internal static VersionStamp Read(SafeFileHandle handle)
        {
            if (!GetFileInformationByHandle(handle, out var info)) throw Failure();
            return new(info.volume, info.indexHigh, info.indexLow, info.sizeHigh, info.sizeLow, info.written.High, info.written.Low);
        }
    }

    private const uint DeleteAccess = 0x10000;
    internal static SafeFileHandle OpenForRename(string path)
    {
        CheckLink(path);
        return Open(path, 0x80000000 | DeleteAccess, FileShare.Read);
    }

    private static SafeFileHandle Open(string path, uint access, FileShare share)
    {
        var handle = CreateFileW(path, access, share, IntPtr.Zero, FileMode.Open, 0x02000000, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = Failure();
        handle.Dispose();
        throw error;
    }

    // FILE_RENAME_INFO com ReplaceIfExists = FALSE e RootDirectory = NULL. O nome da origem nunca é reaberto.
    internal static void Rename(SafeFileHandle handle, string destination)
    {
        byte[] name = Encoding.Unicode.GetBytes(Path.GetFullPath(destination));
        int lengthOffset = 2 * IntPtr.Size;
        var buffer = new byte[lengthOffset + sizeof(int) + name.Length + sizeof(char)];
        BitConverter.TryWriteBytes(buffer.AsSpan(lengthOffset), name.Length);
        name.CopyTo(buffer, lengthOffset + sizeof(int));
        if (!SetFileInformationByHandle(handle, 3, buffer, (uint)buffer.Length)) throw Failure();
    }

    private static IOException Failure() => new(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security, FileMode creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Identity data);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, byte[] data, uint size);
}

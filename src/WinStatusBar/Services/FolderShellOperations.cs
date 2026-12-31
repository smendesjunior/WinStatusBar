using System.Runtime.InteropServices;
using WinStatusBar.Core.Metrics;
using WinStatusBar.Core.QuickActions;

namespace WinStatusBar.Services;

internal sealed record FolderOperationResult(bool Started, bool Completed, string Message);

internal static class FolderShellOperations
{
    private static readonly HashSet<string> Active = new(StringComparer.OrdinalIgnoreCase);

    public static Task<FolderOperationResult> TransferAsync(IEnumerable<string> sources, string destination, bool move,
        IntPtr owner = default, CancellationToken token = default) =>
        RunAsync(move ? 1u : 2u, sources.ToArray(), destination, owner, token);

    public static Task<FolderOperationResult> DeleteAsync(RecentFolderItem[] items, IntPtr owner, CancellationToken token) =>
        RunAsync(3, items.Select(i => i.Path).ToArray(), null, owner, token, items);

    public static Task<FolderOperationResult> RenameAsync(string source, string destination, IntPtr owner = default,
        CancellationToken token = default, RecentFolderItem? expected = null) =>
        RunAsync(4, [source], destination, owner, token, expected is null ? null : [expected]);

    public static Task<FolderOperationResult> NewFolderAsync(string path, CancellationToken token) =>
        RunExclusiveAsync([path], () =>
        {
            for (int n = 1; ; n++)
            {
                token.ThrowIfCancellationRequested();
                string name = n == 1 ? "Nova pasta" : $"Nova pasta ({n})";
                // Reserva o nome em uma única chamada e não recria uma pasta pai removida.
                if (CreateDirectoryW(Path.Combine(path, name), IntPtr.Zero)) return true;
                int error = Marshal.GetLastWin32Error();
                if (error is not (80 or 183)) throw new System.ComponentModel.Win32Exception(error);
            }
        }, token);

    private static Task<FolderOperationResult> RunAsync(uint operation, string[] paths, string? destination,
        IntPtr owner, CancellationToken token, RecentFolderItem[]? expected = null)
    {
        if (paths.Length == 0 || paths.Any(p => !Path.IsPathFullyQualified(p)) ||
            (destination is not null && !Path.IsPathFullyQualified(destination)))
            throw new IOException("O item ou a pasta não tem um caminho disponível.");
        var folders = paths.Select(p => Path.GetDirectoryName(p) ?? p).ToList();
        if (destination is not null) folders.Add(operation == 4 ? Path.GetDirectoryName(destination)! : destination);
        return RunExclusiveAsync(folders, () =>
        {
            if (expected is not null && expected.Any(i => !RecentFolderItems.IsCurrent(i)))
                throw new IOException("O item mudou. Confira a lista antes de tentar novamente.");
            var info = new FileOperation
            {
                Window = owner, Operation = operation, From = string.Join('\0', paths) + "\0\0",
                To = destination is null ? null : destination + "\0\0", Flags = 0x40, // FOF_ALLOWUNDO
            };
            // Depois desta chamada, o cancelamento cabe ao diálogo nativo. Não liberar a reserva antes do retorno.
            token.ThrowIfCancellationRequested();
            int result = SHFileOperation(ref info);
            if (result != 0 && !info.Aborted) throw new IOException($"O Windows não concluiu a operação (0x{result:X}).");
            return !info.Aborted && result == 0;
        }, token);
    }

    internal static async Task<FolderOperationResult> RunExclusiveAsync(IEnumerable<string> folders, Func<bool> run, CancellationToken token)
    {
        var keys = folders.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        lock (Active)
        {
            if (keys.Any(Active.Contains)) return new(false, false, "Já há uma operação em andamento nesta pasta.");
            Active.UnionWith(keys);
        }
        try
        {
            bool completed = await ActionSta.Run(run, token).ConfigureAwait(false);
            return new(true, completed, completed ? "" : "Operação interrompida. Alguns itens podem ter sido alterados.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return new(false, false, "Operação cancelada."); }
        catch (Exception ex) { return new(true, false, ex.Message); }
        finally { lock (Active) Active.ExceptWith(keys); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, IntPtr attributes);

    public static void Properties(string path)
    {
        var info = new ExecuteInfo { Size = Marshal.SizeOf<ExecuteInfo>(), Mask = 0x0000000C, Verb = "properties", File = path, Show = 1 };
        if (!ShellExecuteEx(ref info)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public IntPtr Window; public uint Operation;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr Mappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? ProgressTitle;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ExecuteInfo
    {
        public int Size; public uint Mask; public IntPtr Window;
        public string? Verb, File, Parameters, Directory; public int Show;
        public IntPtr Instance, IdList; public string? Class; public IntPtr ClassKey; public uint HotKey;
        public IntPtr Icon, Process;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref FileOperation info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShellExecuteEx(ref ExecuteInfo info);
}

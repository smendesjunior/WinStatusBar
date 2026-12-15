using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using WinStatusBar.Core.Ai.Local;

namespace WinStatusBar.Clip;

/// <summary>O histórico guarda só o nome do app. Os caminhos de ícones vêm dos processos locais, nunca do texto copiado.</summary>
internal static class ClipSourceIcons
{
    const int Capacity = 96;
    static readonly Dictionary<string, string> paths = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, Task<ImageSource?>> icons = new(StringComparer.OrdinalIgnoreCase);
    static Task? scan;
    static long nextScan;

    // Chamado em segundo plano, tanto na captura quanto no filtro do app em foco.
    public static string? NameForWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || Native.IsShellWindow(hwnd)) return null;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == 0 || pid == Environment.ProcessId ? null : Register(pid);
    }

    public static string? Register(uint pid, string? processName = null)
    {
        try
        {
            string? path = SystemSnapshot.ImagePath(pid);
            if (path is not [_, ':', '\\', ..] || new DriveInfo(path[..3]).DriveType != DriveType.Fixed)
                return processName;
            string name = processName ?? Path.GetFileNameWithoutExtension(path);
            try
            {
                var description = FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!string.IsNullOrWhiteSpace(description)) name = description.Trim();
            }
            catch { } // O executável pode não ter informações de versão.
            lock (paths)
            {
                if (paths.Count >= Capacity && !paths.ContainsKey(name)) paths.Remove(paths.Keys.First());
                paths[name] = path;
            }
            return name;
        }
        catch { return processName; }
    }

    // Thread da interface. Cartões do mesmo app compartilham também a leitura em andamento.
    public static async Task<ImageSource?> GetAsync(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        string? path;
        lock (paths) path = paths.GetValueOrDefault(source);
        if (path is null)
        {
            // Itens de sessões anteriores. Uma única varredura para todos os cartões visíveis.
            if (scan is null || (scan.IsCompleted && Environment.TickCount64 >= nextScan))
            {
                nextScan = Environment.TickCount64 + 60_000;
                scan = Task.Run(IndexWindows);
            }
            await scan;
            lock (paths) path = paths.GetValueOrDefault(source);
            if (path is null) return null;
        }
        if (!icons.TryGetValue(path, out var task))
        {
            if (icons.Count >= Capacity) icons.Remove(icons.Keys.First());
            icons[path] = task = LoadAsync(path);
        }
        return await task;
    }

    static async Task<ImageSource?> LoadAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var icon = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 32, ThumbnailOptions.UseCurrentScale);
            if (icon is null) return null;
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(icon);
            return bitmap;
        }
        catch { return null; }
    }

    static void IndexWindows()
    {
        var pids = new HashSet<uint>();
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd))
            {
                Native.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != 0) pids.Add(pid);
            }
            return true;
        }, IntPtr.Zero);
        foreach (uint pid in pids) Register(pid);
    }

    delegate bool EnumProc(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr param);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
}

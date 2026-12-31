using System.ComponentModel;
using System.Diagnostics;

namespace WinStatusBar.Core.Integration;

public enum ShellLaunchStatus { Requested, Unavailable, Error }

public sealed record ShellLaunch(ShellLaunchStatus Status, string Message)
{
    public bool Requested => Status == ShellLaunchStatus.Requested;

    public static ShellLaunch Folder(string path, Func<string, bool> exists, Func<ProcessStartInfo, IDisposable?> start)
        => exists(path) ? Request("explorer.exe", $"\"{path}\"", start)
            : new(ShellLaunchStatus.Unavailable, "A pasta não está disponível. Verifique o caminho e tente novamente.");

    public static ShellLaunch Request(string target, string? args, Func<ProcessStartInfo, IDisposable?> start)
    {
        try
        {
            var info = new ProcessStartInfo(target) { UseShellExecute = true };
            if (args is not null) info.Arguments = args;
            // O Shell pode encaminhar a solicitação para uma janela existente e devolver null.
            // Mesmo quando há um processo, sua criação não confirma a abertura do item.
            using var process = start(info);
            return new(ShellLaunchStatus.Requested, "");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3 or 1155)
        {
            return new(ShellLaunchStatus.Unavailable, "O item ou o aplicativo para abri-lo não está disponível.");
        }
        catch (Exception ex)
        {
            return new(ShellLaunchStatus.Error, $"O Windows não conseguiu abrir o item. {ex.Message}");
        }
    }
}

using System.Diagnostics;
using WinStatusBar.Core.Integration;

namespace WinStatusBar.Services;

/// <summary>Abre aplicativos nativos do Windows pelo Shell (UseShellExecute = true).</summary>
public static class WindowsLauncherService
{
    public const string SettingsAumid = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
    public const string StoreAumid = "Microsoft.WindowsStore_8wekyb3d8bbwe!App";
    public static string TaskManagerPath => Path.Combine(Environment.SystemDirectory, "Taskmgr.exe");

    public static void TaskManager() => Shell(TaskManagerPath);
    public static void Settings() => Shell("ms-settings:");
    public static void Store() => Shell("ms-windows-store:");
    public static void AgentApp(bool codex)
    {
        string family = codex ? "OpenAI.Codex_2p2nqsd0c76g0" : "AnthropicPBC.Claude_fnn82j28hfe8t";
        if (IconService.PackagePath(family) is not null)
            Shell("explorer.exe", @"shell:AppsFolder\" + family + (codex ? "!App" : "!Claude"));
        else Shell(codex ? "codex://" : "claude://");
    }

    /// <summary>Abre uma conversa no app do Codex (codex://threads/&lt;id&gt;). Id fora do formato é ignorado.</summary>
    public static void CodexThread(string threadId)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(threadId ?? "", "^[0-9A-Za-z-]{8,64}$"))
        {
            Report(new(ShellLaunchStatus.Unavailable, "Não foi possível abrir a conversa. O identificador é inválido."));
            return;
        }
        Shell("codex://threads/" + threadId);
    }

    public static ShellLaunch Shell(string target, string? args = null) =>
        Report(ShellLaunch.Request(target, args, Process.Start));

    public static ShellLaunch OpenFolder(string path) =>
        Report(ShellLaunch.Folder(path, Directory.Exists, Process.Start));

    private static ShellLaunch Report(ShellLaunch result)
    {
        if (!result.Requested)
        {
            App.Log("Falha ao abrir: " + result.Message);
            App.Current.Notify("Não foi possível abrir", result.Message);
        }
        return result;
    }
}

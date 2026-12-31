using System.Diagnostics;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Codex;
using WinStatusBar.Core.Ai.Gemini;

namespace WinStatusBar.Core.Integration;

/// <summary>O auxiliar recebe o mesmo executável escolhido pelo chat, sem uma nova busca no PATH do terminal.</summary>
public static class AccountTools
{
    internal static string? ScriptPath(string baseDirectory, string? developmentDirectory)
    {
        static string? Find(string directory)
        {
            if (!Path.IsPathFullyQualified(directory) || new DirectoryInfo(directory).LinkTarget is not null) return null;
            var file = new FileInfo(Path.Combine(directory, "account-action.ps1"));
            return file.Exists && file.LinkTarget is null ? file.FullName : null;
        }

        if (!string.IsNullOrWhiteSpace(developmentDirectory) && Find(developmentDirectory) is { } dev) return dev;
        return Find(Path.Combine(baseDirectory, "AccountTools"));
    }

    public static ProcessStartInfo? Prepare(string provider, string action)
    {
        string? dev = null;
#if DEBUG
        dev = Environment.GetEnvironmentVariable("WSB_ACCOUNT_TOOLS_DIR");
#endif
        string script = ScriptPath(AppContext.BaseDirectory, dev)
            ?? throw new FileNotFoundException("Script de conexão ausente.");
        var gemini = provider == "gemini" ? GeminiCli.Find() : null;
        string? cli = provider switch
        {
            "claude" => AgentPrompt.FindClaudeExecutable(),
            "codex" => CodexAppServerClient.FindCodexExecutable(),
            "gemini" => gemini?.Node,
            _ => null
        };
        return cli is null ? null : Launch(script, provider, action, cli, gemini?.Script);
    }

    internal static ProcessStartInfo Launch(string script, string provider, string action, string cli, string? geminiScript)
    {
        bool gemini = provider == "gemini";
        string name = Path.GetFileName(cli);
        if (!Path.IsPathFullyQualified(cli) || !File.Exists(cli) ||
            (gemini ? action != "manage" || !name.Equals("node.exe", StringComparison.OrdinalIgnoreCase)
                || geminiScript is null || !Path.IsPathFullyQualified(geminiScript) || !File.Exists(geminiScript)
                : provider is not ("claude" or "codex") || action is not ("login" or "logout" or "status")
                    || !(name.Equals(provider + ".exe", StringComparison.OrdinalIgnoreCase)
                        || name.Equals(provider + ".cmd", StringComparison.OrdinalIgnoreCase))))
            throw new ArgumentException("Executável de conexão inválido.");

        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(script)!,
            ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Provider", provider,
                             "-Action", action, "-CliPath", cli }
        };
        if (gemini)
        {
            info.ArgumentList.Add("-GeminiScript");
            info.ArgumentList.Add(geminiScript!);
        }
        return info;
    }
}

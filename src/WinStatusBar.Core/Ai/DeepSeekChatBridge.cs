namespace WinStatusBar.Core.Ai;

/// <summary>O chat do site e a API com chave têm credenciais, sessões e históricos separados.</summary>
public static class DeepSeekChatBridge
{
    public static Func<string, AgentPrompt.Options, Action<string>, CancellationToken, Task<AgentPrompt.Result>>? Runner { get; set; }
    public static Func<bool>? Connected { get; set; }
    public const string LoginMessage = "Entre em Configurações › IAs e contas › DeepSeek Chat e feche a janela de login.";
    public const string Home = "https://chat.deepseek.com/";

    // O site pode abrir uma janela vazia durante o clique e preencher o endereço em seguida.
    public static bool AllowLoginPopup(bool interactive, string? source, string? destination)
    {
        if (!interactive || !Uri.TryCreate(source, UriKind.Absolute, out var page) ||
            page.GetLeftPart(UriPartial.Authority) != Home.TrimEnd('/')) return false;
        if (string.IsNullOrEmpty(destination) || destination.Equals("about:blank", StringComparison.OrdinalIgnoreCase)) return true;
        return Uri.TryCreate(destination, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.UserInfo.Length == 0 && !uri.IsLoopback;
    }
    public static AgentPrompt.Catalog Catalog() => Runner is not null && Connected?.Invoke() == true
        ? new([new("app", "Modo do site", [], null)], "app", null, null)
        : new([], "app", null, LoginMessage);

    public static Task<AgentPrompt.Result> RunAsync(string prompt, AgentPrompt.Options options, Action<string> onText, CancellationToken ct)
        => Runner is { } run && !options.Ephemeral ? run(prompt, options, onText, ct)
            : Task.FromResult(new AgentPrompt.Result("", null, options.Ephemeral ? "O DeepSeek Chat não atende chamadas auxiliares." : LoginMessage));
}

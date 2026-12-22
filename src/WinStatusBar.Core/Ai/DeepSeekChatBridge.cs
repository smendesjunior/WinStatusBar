namespace WinStatusBar.Core.Ai;

/// <summary>O chat do site e a API com chave têm credenciais, sessões e históricos separados.</summary>
public static class DeepSeekChatBridge
{
    public static Func<string, AgentPrompt.Options, Action<string>, CancellationToken, Task<AgentPrompt.Result>>? Runner { get; set; }
    public static Func<bool>? Connected { get; set; }
    public const string LoginMessage = "Entre em Configurações › IAs e contas › DeepSeek Chat e feche a janela de login.";
    public static AgentPrompt.Catalog Catalog() => Runner is not null && Connected?.Invoke() == true
        ? new([new("app", "Modo do site", [], null)], "app", null, null)
        : new([], "app", null, LoginMessage);

    public static Task<AgentPrompt.Result> RunAsync(string prompt, AgentPrompt.Options options, Action<string> onText, CancellationToken ct)
        => Runner is { } run && !options.Ephemeral ? run(prompt, options, onText, ct)
            : Task.FromResult(new AgentPrompt.Result("", null, options.Ephemeral ? "O DeepSeek Chat não atende chamadas auxiliares." : LoginMessage));
}

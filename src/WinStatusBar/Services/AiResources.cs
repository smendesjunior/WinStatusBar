namespace WinStatusBar.Services;

/// <summary>
/// Recursos que cada IA do chat mantém abertos fora da barra (11/11/2026): as páginas ocultas (WebView2) e o Lenovo Qira.
/// Regra: escolher uma IA não abre nada; os recursos abrem no envio da pergunta, fecham pouco depois da resposta
/// (espera das configurações) e, quando a pessoa troca de IA, os da anterior fecham na hora.
/// </summary>
internal static class AiResources
{
    /// <summary>A pessoa escolheu outra IA no chat: fecha o que as demais deixaram aberto. Quem estiver respondendo fica.</summary>
    public static void ReleaseOthers(string current)
    {
        if (current == "auto") return; // a IA só é conhecida no envio
        if (current != "gemini") Run("Gemini", async () => await GeminiWebSession.ReleaseAsync());
        if (current != "copilot") Run("Copilot", async () => await CopilotWebSession.ReleaseAsync());
        if (current != "deepseek-chat") Run("DeepSeek Chat", async () => await DeepSeekWebSession.ReleaseAsync());
        if (current != "qira") Run("Qira", async () => await QiraHubSession.ReleaseAsync());
        // O Ollama é compartilhado. /api/ps não indica uso exclusivo pela barra.
        // O modelo segue o keep_alive enviado em cada pedido, inclusive "Sempre carregado".
    }

    /// <summary>A barra vai fechar: nada do que ela abriu fica para trás.</summary>
    public static void ReleaseAllForExit()
    {
        try { QiraHubSession.ReleaseAsync().Wait(TimeSpan.FromSeconds(4)); } catch { }
    }

    private static async void Run(string what, Func<Task> release)
    {
        try { await release(); }
        catch (Exception ex) { App.Log($"Liberar recursos ({what}): {ex.Message}"); }
    }
}

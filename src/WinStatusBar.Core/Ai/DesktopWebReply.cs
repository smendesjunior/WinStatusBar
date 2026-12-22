using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai;

internal static class DesktopWebReply
{
    // As páginas renderizam Markdown e podem incluir os nomes dos botões no texto da resposta.
    // Só aceite a resposta inteira identificada. Não procure comandos dentro de texto ou exemplos.
    public static string Normalize(string answer)
    {
        string reply = Regex.Replace(answer.Trim(),
            @"(?:\s+thumb_up\s+thumb_down\s+refresh\s+more_horiz)\z", "",
            RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
        var block = Regex.Match(reply, @"\A(?:(?:text|plaintext|json|Plain Text|arrow_circle_down|content_copy|Copy code|Copiar código)\s+)*```(?:text|plaintext|json)?\s*(WSB_DESKTOP\b[\s\S]*?)\s*```\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));
        if (block.Success) reply = block.Groups[1].Value;
        if (!reply.StartsWith("WSB_DESKTOP", StringComparison.Ordinal)) return reply;
        string json = reply["WSB_DESKTOP".Length..].Trim();
        if (!json.StartsWith('{') || !json.EndsWith('}') || json.Contains("```"))
            throw new InvalidOperationException("Responda com um bloco de texto contendo WSB_DESKTOP e um objeto JSON completo.");
        return "```winstatusbar-desktop\n" + json + "\n```";
    }
}

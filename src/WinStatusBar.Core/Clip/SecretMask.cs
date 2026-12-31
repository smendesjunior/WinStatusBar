using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Clip;

/// <summary>
/// Esconde chaves e tokens na pré-visualização da área de transferência (API da OpenAI/Anthropic, GitHub, Google,
/// AWS, Slack e chaves privadas): mostra só o começo e o fim. O conteúdo copiado continua inteiro.
/// </summary>
public static partial class SecretMask
{
    [GeneratedRegex(@"\b(?:sk-(?:proj-|svcacct-|admin-|ant-)?[A-Za-z0-9_\-]{20,}|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,}|AIza[0-9A-Za-z_\-]{35}|AKIA[0-9A-Z]{16}|xox[abprs]-[A-Za-z0-9\-]{10,})")]
    private static partial Regex Token();
    [GeneratedRegex(@"-----BEGIN ([A-Z ]*PRIVATE KEY)-----[\s\S]*?(?:-----END \1-----|$)")]
    private static partial Regex PrivateKey();

    /// <summary>Um token que cruza o corte deve sair inteiro, inclusive o prefixo que pareceria texto comum.</summary>
    public static string Preview(string text, int limit)
    {
        if (text.Length <= limit) return Mask(text);
        // A maior assinatura de tamanho mínimo é github_pat_ + 40. Não percorrer o restante de uma cópia enorme.
        ReadOnlySpan<char> window = text.AsSpan(0, Math.Min(text.Length, checked(limit + 128)));
        foreach (var match in Token().EnumerateMatches(window))
            if (match.Index < limit && match.Index + match.Length > limit)
                return Mask(text[..match.Index]) + "••••••";
        int end = limit > 0 && char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
        return Mask(text[..end]);
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:sk-|xai-)[A-Za-z0-9_\-]{6,}|\b(?i:Bearer|Basic)\s+[^\s""',}]+|\beyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+")]
    private static partial Regex LogToken();
    [GeneratedRegex("""(?i)(?<prefix>\b(?:api[ _-]?key|access[ _-]?token|refresh[ _-]?token|token|password|passwd|secret|client_secret|cookie|authorization|x-api-key)["']?\s*[:=]\s*)(?:"(?:\\.|[^"\\])*"|'[^']*'|[^\s,;}]+)""")]
    private static partial Regex Credential();
    [GeneratedRegex(@"(?i)\bhttps?://[^\s""'<>]+")]
    private static partial Regex LogUrl();

    /// <summary>O registro não precisa dos prefixos e sufixos usados na prévia da área de transferência.</summary>
    public static string ForLog(string text, string? knownSecret = null)
    {
        if (!string.IsNullOrEmpty(knownSecret)) text = text.Replace(knownSecret, "•••", StringComparison.Ordinal);
        text = PrivateKey().Replace(text, "•••");
        text = LogUrl().Replace(text, "•••");
        text = LogToken().Replace(text, m => m.Value.StartsWith("sk-", StringComparison.Ordinal) ? "sk-•••"
            : m.Value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? "Bearer •••" : "•••");
        text = Credential().Replace(text, m => m.Value.EndsWith("Bearer", StringComparison.OrdinalIgnoreCase)
            ? m.Value : m.Groups["prefix"].Value + "•••");
        return Token().Replace(text, "•••");
    }

    public static string Mask(string text)
    {
        if (text.Length < 16) return text;
        text = PrivateKey().Replace(text, m => $"-----BEGIN {m.Groups[1].Value}----- •••••• (oculta)");
        return Token().Replace(text, m => m.Value[..Math.Min(11, m.Value.Length / 3)] + "••••••" + m.Value[^4..]);
    }
}

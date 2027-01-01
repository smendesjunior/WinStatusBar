using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai;

/// <summary>Leitura da conta Microsoft (pt-BR e inglês): plano ("Gerenciar: Microsoft 365 Family") e "Saldo de crédito de IA".</summary>
public static class MicrosoftCreditsText
{
    public sealed record Credits(int? Remaining, int? Total, int? Used, string? Plan);

    public static Credits? Parse(string text)
    {
        string? plan = Regex.Match(text, @"(?:Gerenciar|Manage)\s*:\s*(Microsoft 365 [^\r\n]{1,40}|Copilot Pro[^\r\n]{0,20})", RegexOptions.IgnoreCase) is { Success: true } pm ? pm.Groups[1].Value.Trim() : null;
        var labels = Regex.Matches(text, @"(?im)^[ \t]*(?:Saldo de créditos? de IA|AI credit balance|AI credits)\s*:?[ \t]*(?=\d|\r?$)");
        Credits? NoBalance() => plan is null ? null : new(null, null, null, plan);
        if (labels.Count != 1) return NoBalance();
        // Um único saldo, no bloco do rótulo. Não aceitar um pedaço de um número negativo,
        // decimal ou longo, nem associar números de outro cartão à assinatura.
        string block = text[(labels[0].Index + labels[0].Length)..].TrimStart();
        var match = Regex.Match(block, @"(?i)\A(?:(?:Sua assinatura inclui|Your subscription includes)[^\r\n]{0,220}\s+)?(?:(?:Total restante|Total remaining|Remaining)\s*:?\s*)?([0-9]{1,10})\s*/\s*([0-9]{1,10})\s*(?:créditos|credits)\b");
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out int remaining)
            || !int.TryParse(match.Groups[2].Value, out int total) || total <= 0 || remaining > total)
            return NoBalance();
        string rest = block[match.Length..].TrimStart();
        rest = rest[..Math.Min(rest.Length, 256)];
        if (Regex.IsMatch(rest, @"(?i)\d\s*/\s*\d+\s*(?:créditos|credits)")) return NoBalance();
        int? used = null;
        var usage = Regex.Match(rest, @"(?i)\A([^\s]+)\s+(?:usados?|used)\b");
        if (usage.Success)
        {
            if (!int.TryParse(usage.Groups[1].Value, System.Globalization.NumberStyles.None, null, out int count)
                || count != total - remaining) return NoBalance();
            used = count;
        }
        return new(remaining, total, used, plan);
    }

    public static bool IsSource(string? address)
        => Uri.TryCreate(address, UriKind.Absolute, out var url) && url.Scheme == "https" && url.IsDefaultPort
            && url.Host == "account.microsoft.com" && (url.AbsolutePath == "/services" || url.AbsolutePath.StartsWith("/services/", StringComparison.Ordinal));

    /// <summary>
    /// Nova leitura dos créditos? Com login: quando a última venceu o intervalo. Sem login mas com o perfil do navegador
    /// gravado: a cada 30 min, para voltar sozinha depois que a pessoa entra de novo (a Microsoft às vezes pede o código
    /// do autenticador e, antes, a barra parava de tentar para sempre).
    /// </summary>
    public static bool ShouldRefresh(bool? signedIn, DateTimeOffset? updated, DateTimeOffset now, TimeSpan interval, bool hasProfile)
        => signedIn switch
        {
            true => updated is null || now - updated >= interval,
            false => hasProfile && (updated is null || now - updated >= TimeSpan.FromMinutes(30)),
            null => hasProfile,
        };

    /// <summary>A página de login da Microsoft pede ação da pessoa (senha, código, conta), e não só redireciona.</summary>
    public static bool AsksForSignIn(string text)
        => Regex.IsMatch(text, @"digite (o código|sua senha|a senha)|insira (o código|sua senha)|enter (the code|your password|password)|código gerado|authenticator app|aplicativo autenticador|escolha uma conta|pick an account|entrar com (a|sua) conta|^\s*(entrar|sign in)\s*$|e-mail, telefone ou skype|email, phone, or skype", RegexOptions.IgnoreCase | RegexOptions.Multiline);
}

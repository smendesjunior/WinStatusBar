using System.Net;
using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Clip;

/// <summary>Prévia local para o cartão. O endereço de exibição nunca substitui o link original ao colar ou abrir.</summary>
public sealed record ClipLink(string Host, string Title, string Address)
{
    private static readonly ClipLink Fallback = new("Link", "Link", "");

    public static ClipLink From(string? text, string? html)
    {
        if (text is not { Length: > 0 and <= 2048 }) return Fallback;
        string value = text.Trim();
        if (value.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) value = "https://" + value;
        // O Uri trata a consulta do FTP como parte do caminho. Removê-la antes de interpretar o endereço.
        if (!Uri.TryCreate(WithoutParameters(value), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https" or "ftp" or "mailto") || uri.Host is "" or "www.")
            return Fallback;

        string host = SecretMask.Mask(uri.Host);
        if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
        if (uri.Scheme == "mailto")
        {
            string name = WithoutParameters(Uri.UnescapeDataString(uri.UserInfo)).Split(':')[0];
            if (name.Length == 0 || name.Any(char.IsControl)) return Fallback;
            string email = SecretMask.Mask(name + "@" + uri.Host);
            return new(host, email, "mailto:" + email);
        }

        string server = uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
        string path = WithoutParameters(Uri.UnescapeDataString(uri.AbsolutePath));
        if (path.Any(char.IsControl) || path.Contains("://") || path.Contains('@')) path = "";
        string address = SecretMask.Mask(server + path);
        string title = HtmlTitle(html) ?? PathTitle(path, host);
        return new(host, title, address);
    }

    private static string WithoutParameters(string value)
    {
        int end = value.IndexOfAny(['?', '#']);
        return end < 0 ? value : value[..end];
    }

    private static string PathTitle(string path, string host)
    {
        string last = path.TrimEnd('/');
        string slug = last[(last.LastIndexOf('/') + 1)..];
        // Verificar antes de trocar os separadores, que também aparecem nas chaves de API.
        if (slug.Length is 0 or > 160 || SecretMask.Mask(slug) != slug) return host;
        if (slug.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) slug = slug[..^5];
        string title = slug.Replace('-', ' ').Replace('_', ' ').Trim();
        return title.Length == 0 || title.Equals("index", StringComparison.OrdinalIgnoreCase) ? host : title;
    }

    private const RegexOptions Options = RegexOptions.NonBacktracking | RegexOptions.Singleline |
                                         RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Anchor = new(@"<a\b[^>]*>(.*?)</a\s*>", Options);
    private static readonly Regex PageTitle = new(@"<title\b[^>]*>(.*?)</title\s*>", Options);
    private static readonly Regex Markup = new(@"<[^>]*>", Options);

    private static string? HtmlTitle(string? html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        string fragment = html[..Math.Min(html.Length, 16_384)];
        var match = Anchor.Match(fragment);
        if (!match.Success) match = PageTitle.Match(fragment);
        if (!match.Success) return null;
        string text = WebUtility.HtmlDecode(Markup.Replace(match.Groups[1].Value, "")).Trim();
        // Alguns navegadores repetem o endereço completo como rótulo, inclusive credenciais e parâmetros.
        if (text.Length is 0 or > 160 || text.Contains("://") || text.IndexOfAny(['?', '#', '@']) >= 0)
            return null;
        return SecretMask.Mask(string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
    }
}

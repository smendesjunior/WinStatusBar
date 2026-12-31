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
        string title = HtmlTitle(html, value) ?? PathTitle(path, host);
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
    private static readonly Regex Anchor = new(@"<a\b([^>]*)>(.*?)</a\s*>", Options);
    private static readonly Regex Attribute = new("""\s+([^\s"'<>/=]+)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'<>]+))""", Options);
    private static readonly Regex PageTitle = new(@"<title\b[^>]*>(.*?)</title\s*>", Options);
    private static readonly Regex Markup = new(@"<[^>]*>", Options);

    private static string? HtmlTitle(string? html, string address)
    {
        if (string.IsNullOrEmpty(html) || !Uri.TryCreate(address, UriKind.Absolute, out var copied)) return null;
        const string start = "<!--StartFragment-->", end = "<!--EndFragment-->";
        int from = html.IndexOf(start, StringComparison.OrdinalIgnoreCase);
        from = from < 0 ? 0 : from + start.Length;
        int length = Math.Min(html.Length - from, 16_384);
        int until = html.IndexOf(end, from, length, StringComparison.OrdinalIgnoreCase);
        string fragment = html.Substring(from, until < 0 ? length : until - from);
        string? label = null;
        bool hasAnchor = false;
        foreach (Match anchor in Anchor.Matches(fragment))
        {
            hasAnchor = true;
            foreach (Match attr in Attribute.Matches(anchor.Groups[1].Value))
            {
                if (!attr.Groups[1].Value.Equals("href", StringComparison.OrdinalIgnoreCase)) continue;
                var href = WebUtility.HtmlDecode(attr.Groups[2].Value + attr.Groups[3].Value + attr.Groups[4].Value);
                if (Uri.TryCreate(href, UriKind.Absolute, out var link) && SameAddress(copied, link))
                    label = anchor.Groups[2].Value;
                break;
            }
            if (label != null) break;
        }
        if (!hasAnchor) label = PageTitle.Match(fragment).Groups[1].Value;
        if (string.IsNullOrWhiteSpace(label)) return null;
        string text = WebUtility.HtmlDecode(Markup.Replace(label, "")).Trim();
        // Alguns navegadores repetem o endereço completo como rótulo, inclusive credenciais e parâmetros.
        if (text.Length is 0 or > 160 || text.Contains("://") || text.IndexOfAny(['?', '#', '@']) >= 0)
            return null;
        return SecretMask.Mask(string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
    }

    private static bool SameAddress(Uri copied, Uri link)
    {
        if (copied.AbsoluteUri == link.AbsoluteUri) return true;
        // O texto copiado também pode vir como www.exemplo.org, sem esquema.
        return copied.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) &&
               new UriBuilder(copied) { Host = copied.Host[4..] }.Uri.AbsoluteUri == link.AbsoluteUri;
    }
}

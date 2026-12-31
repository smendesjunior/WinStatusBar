using System.Text;
using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai.Codex;

/// <summary>Chaves usadas pela integração e verificadas pelo instalador ao remover a barra.</summary>
public static partial class CodexToml
{
    // ------------------------------------------------------------------ TOML (só chaves de nível superior)
    [GeneratedRegex(@"^\s*\[")] private static partial Regex TableLine();

    /// <summary>
    /// Onde acaba o nível superior (a primeira tabela) e quais linhas antes dela começam uma chave. Uma linha dentro de um
    /// texto de várias linhas ("""…""" ou '''…''') ou de uma lista aberta não é tabela nem chave, mesmo começando com "["
    /// (lista de listas, "[IMPORTANTE]" nas instruções) ou parecendo "chave = valor".
    /// </summary>
    private static (int End, bool[] Starts) TopLevel(List<string> lines)
    {
        var starts = new bool[lines.Count];
        string? text = null; // aspas que fecham o texto de várias linhas aberto
        int depth = 0;       // listas e tabelas em linha abertas
        for (int i = 0; i < lines.Count; i++)
        {
            bool top = text is null && depth == 0;
            if (top && TableLine().IsMatch(lines[i])) return (i, starts);
            starts[i] = top;
            Scan(lines[i], ref text, ref depth);
        }
        return (lines.Count, starts);
    }

    /// <summary>Avança o estado por uma linha: textos (com \" escapado nos de aspas duplas), comentário e colchetes fora de texto.</summary>
    private static void Scan(string line, ref string? text, ref int depth)
    {
        int i = 0;
        while (i < line.Length)
        {
            if (text is not null)
            {
                int close = CloseOf(line, i, text);
                if (close < 0) return; // o texto continua na linha seguinte
                i = close + 3;
                text = null;
                continue;
            }
            char c = line[i];
            if (c == '#') return;
            if (c is '"' or '\'')
            {
                if (i + 2 < line.Length && line[i + 1] == c && line[i + 2] == c) { text = new string(c, 3); i += 3; continue; }
                for (i++; i < line.Length && line[i] != c; i++)
                    if (c == '"' && line[i] == '\\') i++;
                i++;
                continue;
            }
            if (c is '[' or '{') depth++;
            else if (c is ']' or '}' && depth > 0) depth--;
            i++;
        }
    }

    private static int CloseOf(string line, int from, string quotes)
    {
        for (int i = from; i + 2 < line.Length; i++)
        {
            if (quotes[0] == '"' && line[i] == '\\') { i++; continue; }
            if (line[i] == quotes[0] && line[i + 1] == quotes[0] && line[i + 2] == quotes[0]) return i;
        }
        return -1;
    }

    private static Regex KeyLine(string key) => new($@"^\s*{Regex.Escape(key)}\s*=\s*(.*)$");

    /// <summary>Valor de uma chave de texto do nível superior ("..." ou '...'); null se não há.</summary>
    public static string? Get(string toml, string key)
    {
        var lines = toml.Replace("\r\n", "\n").Split('\n').ToList();
        var (end, starts) = TopLevel(lines);
        var re = KeyLine(key);
        for (int i = 0; i < end; i++)
            if (starts[i] && re.Match(lines[i]) is { Success: true } m) return ParseString(m.Groups[1].Value);
        return null;
    }

    private static string? ParseString(string raw)
    {
        raw = raw.Trim();
        if (raw.StartsWith('\'') && raw.IndexOf('\'', 1) is int end and > 0) return raw[1..end];
        if (!raw.StartsWith('"')) return null;
        var sb = new StringBuilder();
        for (int i = 1; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == '"') return sb.ToString();
            if (c == '\\' && i + 1 < raw.Length)
            {
                char n = raw[++i];
                sb.Append(n switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => n });
            }
            else sb.Append(c);
        }
        return null;
    }

    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>Troca (ou acrescenta no início) uma chave de texto do nível superior; null tira a chave.</summary>
    public static string Set(string toml, string key, string? value)
    {
        string newline = toml.Contains("\r\n") ? "\r\n" : "\n";
        var lines = toml.Replace("\r\n", "\n").Split('\n').ToList();
        var (end, starts) = TopLevel(lines);
        var re = KeyLine(key);
        int at = -1;
        for (int i = 0; i < end; i++) if (starts[i] && re.IsMatch(lines[i])) { at = i; break; }
        if (value is null) { if (at >= 0) lines.RemoveAt(at); }
        else if (at >= 0) lines[at] = $"{key} = {Quote(value)}";
        else lines.Insert(0, $"{key} = {Quote(value)}");
        return string.Join(newline, lines);
    }

    /// <summary>Endereço que já aponta para este encaminhador (127.0.0.1 ou localhost, porta 11435).</summary>
    public static bool IsGateway(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Port == CodexIntegration.GatewayPort && (u.Host is "127.0.0.1" or "localhost");
}

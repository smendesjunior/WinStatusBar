using System.Buffers;
using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Clip;

/// <summary>Classifica o texto sem criar elementos XAML nem copiar o conteúdo de cartões grandes.</summary>
public static class ClipTextKind
{
    private static readonly Regex Email = new(@"^[^@\s]+@[^@\s]+\.[A-Za-z]{2,}$");
    private static readonly Regex Number = new(@"^[+\-]?[\d\s.,/()\-:%R$€]+$");
    private static readonly string[] Prefixes =
        ["function", "def ", "select ", "import ", "using ", "<?xml", "<!doctype", "$", "const ", "var ", "public ", "#include"];
    private static readonly SearchValues<char> Symbols = SearchValues.Create("{};=<>");

    public static string Classify(string? text, bool rich)
    {
        ReadOnlySpan<char> value = text.AsSpan().Trim();
        if (value.Length is 4 or 7 && value[0] == '#' && value[1..].IndexOfAnyExcept("0123456789abcdefABCDEF") < 0)
        {
            Span<char> color = stackalloc char[7];
            color[0] = '#';
            for (int i = 0; i < 6; i++)
                color[i + 1] = char.ToUpperInvariant(value[1 + (value.Length == 4 ? i / 2 : i)]);
            return new string(color);
        }
        if (value.Contains('@') && Email.IsMatch(value)) return "email";
        if (value.Length <= 40 && Number.IsMatch(value))
            foreach (char c in value)
                if (char.IsDigit(c)) return "number";
        if (LooksLikeCode(value)) return "code";
        return rich ? "rich" : "text";
    }

    private static bool LooksLikeCode(ReadOnlySpan<char> value)
    {
        if (value.Length < 30 && !value.Contains('\n')) return false;
        foreach (var prefix in Prefixes)
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;

        // A classificação já está decidida ao atingir o limiar. Não varrer o restante do texto.
        int remaining = Math.Max(4, value.Length / 25);
        while (!value.IsEmpty)
        {
            int at = value.IndexOfAny(Symbols);
            if (at < 0) return false;
            if (--remaining == 0) return true;
            value = value[(at + 1)..];
        }
        return false;
    }
}

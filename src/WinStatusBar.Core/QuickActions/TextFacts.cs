using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WinStatusBar.Core.QuickActions;

internal static class TextFacts
{
    // Ordem e multiplicidade importam, inclusive em datas, códigos, valores e medidas repetidas.
    private static readonly Regex Facts = new(
        @"(?:[A-Z]{0,3}\p{Sc}|[+−±-]?\s*\d+(?:[.,/:\-]\d+)*(?:\s*(?:[%‰°º²³]|(?:[µμ°]?\p{L}+[²³]?(?:/\p{L}+[²³]?)?)(?!\p{L})))?" +
        @"|[\p{L}\d_]+(?:[.\-/][\p{L}\d_]+)*)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(300));

    internal static bool Preserved(string original, string next)
    {
        static IEnumerable<string> Tokens(string text) =>
            Facts.Matches(text).Select(m => m.Value.Trim())
                .Where(s => s.Any(c => !char.IsLetter(c)) || s.Count(char.IsUpper) >= 2 || s is
                    "janeiro" or "fevereiro" or "março" or "abril" or "maio" or "junho" or "julho" or "agosto" or
                    "setembro" or "outubro" or "novembro" or "dezembro" or "não" or "sem")
                .Select(s => string.Concat(s.Where(c => !char.IsWhiteSpace(c))));
        return Tokens(original).SequenceEqual(Tokens(next));
    }

    // Em desenho técnico aceita automaticamente apenas acentuação e a remoção
    // de letra duplicada. Nomes internos, abreviações e mudanças ambíguas exigem revisão.
    internal static bool IsSpellingEdit(string original, string next)
    {
        if (original == next) return true;
        if (!Preserved(original, next)) return false;
        string[] before = Regex.Split(original, @"(\P{L}+)");
        string[] after = Regex.Split(next, @"(\P{L}+)");
        if (before.Length != after.Length) return false;
        for (int i = 0; i < before.Length; i++)
        {
            string a = before[i], b = after[i];
            if (a == b) continue;
            if (i % 2 != 0 || b.Length < 4 || a.Skip(i == 0 ? 1 : 0).Any(char.IsUpper)) return false;
            string left = Fold(a), right = Fold(b);
            if (left == right) continue;
            if (left.Length != right.Length + 1 ||
                !Enumerable.Range(1, right.Length).Any(j => left[j] == left[j - 1] && left.Remove(j, 1) == right))
                return false;
        }
        return true;

        static string Fold(string word) => string.Concat(word.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
    }
}

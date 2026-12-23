using System.Globalization;
using System.Text;

namespace WinStatusBar.Core.Settings;

/// <summary>O índice contém rótulos e caminhos da interface, nunca valores das configurações.</summary>
public sealed class SettingsSearchTerm(string label, string location, string keywords = "")
{
    private readonly string _label = Normalize(label);
    private readonly string _path = Normalize(location + " " + keywords);

    public static string Normalize(string text)
    {
        var result = new StringBuilder();
        foreach (char c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) result.Append(char.ToLowerInvariant(c));
            else if (result.Length > 0 && result[^1] != ' ') result.Append(' ');
        }
        return result.ToString().TrimEnd().Replace("wi fi", "wifi", StringComparison.Ordinal);
    }

    public int Score(string query)
    {
        if (query.Length == 0) return 0;
        if (_label == query) return 1000;
        if (_label.StartsWith(query, StringComparison.Ordinal)) return 800;
        if (_label.Contains(query, StringComparison.Ordinal)) return 600;
        int score = 0;
        foreach (var token in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (_label.Contains(token, StringComparison.Ordinal)) score += 40;
            else if (_path.Contains(token, StringComparison.Ordinal)) score++;
            else return 0;
        }
        return score;
    }
}

namespace WinStatusBar.Core.Clip;

/// <summary>A lista, a pesquisa e os contadores usam a mesma seção para cada cartão.</summary>
public static class ClipSections
{
    public const string Pinned = "pinned";

    public static bool Includes(string filter, string section)
        => filter == "all" ? section != Pinned : filter == section;

    public static Dictionary<string, int> Count(IEnumerable<string> sections)
    {
        var counts = new Dictionary<string, int> { ["all"] = 0, [Pinned] = 0 };
        foreach (string section in sections)
        {
            counts[section] = counts.GetValueOrDefault(section) + 1;
            if (section != Pinned) counts["all"]++;
        }
        return counts;
    }
}

namespace WinStatusBar.Core.Integration;

/// <summary>Índice leve do CHANGELOG.md. Só a versão escolhida passa pelo parser de seções e itens.</summary>
public sealed class ChangelogIndex
{
    private readonly string _markdown;
    private readonly List<int> _offsets = [];
    public IReadOnlyList<string> Versions { get; }

    public ChangelogIndex(string markdown)
    {
        _markdown = markdown;
        var versions = new List<string>();
        int start = 0;
        while (start < markdown.Length)
        {
            int end = markdown.IndexOf('\n', start);
            if (end < 0) end = markdown.Length;
            var line = markdown.AsSpan(start, end - start);
            int close = line.StartsWith("## [") ? line.IndexOf(']') : -1;
            if (close >= 4)
            {
                _offsets.Add(start);
                versions.Add(line[4..close].ToString());
            }
            start = end + 1;
        }
        _offsets.Add(markdown.Length);
        Versions = versions;
    }

    public ChangelogVersion Read(int index) =>
        ChangelogParser.Parse(_markdown[_offsets[index].._offsets[index + 1]])[0];
}

namespace WinStatusBar.Core.Ai;

public static class TaskChecklist
{
    public static string? AntigravityFile(string id) =>
        Guid.TryParseExact(id, "D", out var conversation)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".gemini", "antigravity", "brain", conversation.ToString("D"), "task.md")
            : null;

    public static IReadOnlyList<ActivityStep> Parse(string text)
    {
        var steps = new List<ActivityStep>();
        char fence = '\0';
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.StartsWith("~~~") || line.StartsWith("\u0060\u0060\u0060"))
            {
                if (fence == '\0') fence = line[0];
                else if (line[0] == fence) fence = '\0';
                continue;
            }
            if (fence != '\0' || line.Length < 7 || line[0] is not ('-' or '*' or '+')
                || line[1..3] != " [" || line[4] != ']' || !char.IsWhiteSpace(line[5])) continue;
            string? status = line[3] switch
            {
                'x' or 'X' => "completed", '/' or '-' or '~' => "in_progress", ' ' => "pending", _ => null
            };
            if (status != null) steps.Add(new(line[6..].Trim(), status));
        }
        return steps;
    }
}

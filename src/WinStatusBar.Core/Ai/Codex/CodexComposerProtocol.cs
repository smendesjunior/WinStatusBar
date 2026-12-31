using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace WinStatusBar.Core.Ai.Codex;
public sealed record CodexPluginMention(string Id, string Name, string DisplayName, string? RemoteId)
{
    public string Path => "plugin://" + (RemoteId ?? Id);
}
public static class CodexComposerProtocol
{
    // Ignore Markdown code spans and fences, then capture complete @names outside code.
    private static readonly Regex MentionPattern = new(
        @"(?<!`)(?<ticks>`+)(?!`)[\s\S]*?(?<!`)\k<ticks>(?!`)|(?<![\w@])@(?<name>\w[\w-]*)(?![\w.\-@])",
        RegexOptions.CultureInvariant);

    internal static HashSet<string> PluginMentionNames(string text) => MentionPattern.Matches(text)
        .Select(match => match.Groups["name"])
        .Where(name => name.Success)
        .Select(name => name.Value)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static (int Start, string Query)? MentionAt(string text, int caret)
    {
        if (caret < 1 || caret > text.Length) return null;
        var match = Regex.Match(text[..caret], @"(?<![\w@])@([\w-]*)\z");
        return match.Success ? (match.Index, match.Groups[1].Value) : null;
    }

    public static bool Matches(CodexPluginMention plugin, string query) =>
        plugin.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || plugin.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase);

    public static (string Text, int Caret)? InsertMention(string text, int caret, CodexPluginMention plugin)
    {
        if (MentionAt(text, caret) is not { } mention || !Matches(plugin, mention.Query)) return null;
        int end = caret + Regex.Match(text[caret..], @"^[\w-]*").Length;
        string insertion = "@" + plugin.Name + (end < text.Length && char.IsWhiteSpace(text[end]) ? "" : " ");
        return (text[..mention.Start] + insertion + text[end..], mention.Start + insertion.Length);
    }

    /// <summary>Somente confirmação sem campos. Formulários, login e formatos desconhecidos não são respondidos.</summary>
    public static bool IsSimpleConfirmation(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object ||
            args.TryGetProperty("mode", out var mode) && (mode.ValueKind != JsonValueKind.String || mode.GetString() != "form") ||
            !args.TryGetProperty("requestedSchema", out var schema) || schema.ValueKind != JsonValueKind.Object ||
            !schema.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "object" ||
            !schema.TryGetProperty("properties", out var fields) || fields.ValueKind != JsonValueKind.Object || fields.EnumerateObject().Any())
            return false;
        var names = new HashSet<string>();
        foreach (var field in args.EnumerateObject())
            if (!names.Add(field.Name) || field.Name is not ("mode" or "requestedSchema" or "threadId" or "turnId" or
                "serverName" or "message" or "_meta")) return false;
        names.Clear();
        foreach (var field in schema.EnumerateObject())
            if (!names.Add(field.Name) || !(field.Name switch
            {
                "type" or "properties" => true,
                "required" => field.Value.ValueKind == JsonValueKind.Array && field.Value.GetArrayLength() == 0,
                "$schema" or "title" or "description" => field.Value.ValueKind == JsonValueKind.String,
                "additionalProperties" => field.Value.ValueKind == JsonValueKind.False,
                _ => false
            })) return false;
        return true;
    }

    public static IReadOnlyList<CodexPluginMention> ReadPlugins(JsonElement result)
    {
        var plugins = new List<CodexPluginMention>();
        if (!result.TryGetProperty("marketplaces", out var markets)) return plugins;
        foreach (var market in markets.EnumerateArray())
        foreach (var p in market.GetProperty("plugins").EnumerateArray())
        {
            if (!p.GetProperty("installed").GetBoolean() || !p.GetProperty("enabled").GetBoolean()) continue;
            string name = p.GetProperty("name").GetString()!;
            string? display = p.TryGetProperty("interface", out var ui) && ui.ValueKind == JsonValueKind.Object && ui.TryGetProperty("displayName", out var d) ? d.GetString() : null;
            string? remote = p.TryGetProperty("remotePluginId", out var r) ? r.GetString() : null;
            plugins.Add(new(p.GetProperty("id").GetString()!, name, display ?? name, remote));
        }
        return plugins.DistinctBy(p => p.Id).OrderBy(p => p.DisplayName).ToArray();
    }
    public static JsonArray BuildInput(string prompt, IReadOnlyList<string> attachments, IReadOnlyList<CodexPluginMention> plugins,
        IReadOnlySet<string>? mentionNames = null)
    {
        var input = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = prompt, ["text_elements"] = new JsonArray() });
        mentionNames ??= PluginMentionNames(prompt);
        foreach (var p in plugins)
            if (mentionNames.Contains(p.Name))
                input.Add(new JsonObject { ["type"] = "mention", ["name"] = p.Name, ["path"] = p.Path });
        foreach (var file in attachments.Where(f => new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp" }.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant())))
            input.Add(new JsonObject { ["type"] = "localImage", ["path"] = file });
        return input;
    }
}

using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai;

// Uma remoção literal é verificável pelo nome real no Explorer, sem interpretar texto de capturas.
internal sealed record NameRemoval(string Literal, bool PicturesOnly, bool SelectionRequired)
{
    private const string Request = """^\s*(?:por favor,?\s+)?(?:pode\s+)?renome(?:ie|ia|ar)\s+(?:(?:para|pra)\s+mim\s+)?(?:(?:essas|estas|esses|estes|as|os)\s+)?(?<type>fotos|imagens|arquivos)(?:\s+(?<selection>selecionad[ao]s|marcad[ao]s))?(?:\s+d[ae]s[st]a\s+pasta)?,?\s+(?:tirando|removendo|retirando|sem)\s+(?:(?:o|a|a palavra|o texto)\s+)?(?:"(?<word>[^"\r\n]+)"|“(?<word>[^”\r\n]+)”|'(?<word>[^'\r\n]+)'|(?<word>[\p{L}\d_-]+))\s+(?:do nome|dos nomes)(?:\s+dos arquivos)?(?:,?\s+por favor)?[.!?]*\s*$""";
    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".webp", ".gif", ".tif", ".tiff", ".heic", ".heif", ".avif", ".dng", ".raw" };

    internal static NameRemoval? Parse(string text)
    {
        var m = Regex.Match(text, Request, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        string literal = m.Groups["word"].Value;
        return !m.Success || string.IsNullOrWhiteSpace(literal) ? null : new(literal,
            !m.Groups["type"].Value.Equals("arquivos", StringComparison.OrdinalIgnoreCase), m.Groups["selection"].Success);
    }

    internal async Task<AgentPrompt.Result> RunAsync(LocalDesktopInput input, AgentPrompt.Options options,
        Action<string> onText, CancellationToken ct)
    {
        AgentPrompt.Result Reply(string text) => new(text, options.ResumeSession, null);
        if (!options.AllowEdits || options.Desktop is not { } execute)
            return Reply("Ative Editar e o controle do computador para renomear os arquivos. Nada foi alterado.");
        List<string> selected = [];
        var folder = await input.ConfirmFolderAsync(ct, selected);
        if (folder is null && input.Attachments.Count > 0 &&
            input.Attachments.All(p => Path.IsPathFullyQualified(p) && File.Exists(p)))
        {
            var parent = Path.GetDirectoryName(input.Attachments[0]);
            if (parent is not null && input.Attachments.All(p =>
                string.Equals(Path.GetDirectoryName(p), parent, StringComparison.OrdinalIgnoreCase)))
            {
                folder = parent;
                selected.AddRange(input.Attachments.Select(p => Path.GetFileName(p)));
            }
        }
        bool pointsToSelection = input.Folder is not null && Regex.IsMatch(input.Text,
            @"\bes[st][ae]s (fotos|imagens|arquivos)\b(?! d[ae]s[st]a pasta)", RegexOptions.IgnoreCase);
        if (folder is null || (SelectionRequired || pointsToSelection) && selected.Count == 0)
            return Reply("Não consegui confirmar a pasta ou a seleção no Explorador. Nada foi alterado.");

        onText("Conferindo os nomes e possíveis conflitos…");
        List<(string Source, string Target)> plan;
        List<string> skipped = [];
        try { plan = await Task.Run(() => Plan(folder, selected, skipped, ct), ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return Reply("Não consegui conferir a pasta. Nada foi alterado. " + ex.Message); }
        int renamed = 0, index = 0;
        foreach (var (source, target) in plan)
        {
            if (ct.IsCancellationRequested) break;
            onText($"Renomeando {++index} de {plan.Count}…");
            DesktopActionResult result;
            try { result = await execute(new("file", Op: "rename", Path: source, To: target, Cwd: folder), ct); }
            catch (OperationCanceledException) { result = DesktopStatus.Unconfirmed("Renomeação interrompida."); }
            if (result.Success && result.Outcome() == DesktopStatus.Done) renamed++;
            else skipped.Add(Path.GetFileName(source) + " — " + result.Text);
            if (result.Outcome() == DesktopStatus.Partial) break;
        }
        DesktopAgentLoop.Trace?.Invoke($"Executor: file/rename · confirmados {renamed} · pendências {skipped.Count}");
        string summary = renamed == 0 ? "Nenhum arquivo renomeado." : $"Renomeei e conferi {renamed} arquivo(s) na mesma pasta.";
        if (renamed == 0 && skipped.Count == 0) summary += $" Não encontrei nomes correspondentes a “{Literal}” nesse conjunto.";
        if (skipped.Count > 0) summary += $"\nPendências ({skipped.Count})\n• " + string.Join("\n• ", skipped.Take(5));
        if (index < plan.Count) summary += $"\nAinda não processados: {plan.Count - index}. Confira a pasta antes de repetir.";
        return Reply(summary) with { DesktopOutcome = skipped.Count == 0 && index == plan.Count
            ? DesktopStatus.Done : renamed > 0 || index > 0 ? DesktopStatus.Partial : DesktopStatus.Blocked };
    }

    internal List<(string Source, string Target)> Plan(string folder, List<string> selected, List<string> skipped, CancellationToken ct)
    {
        var root = new DirectoryInfo(folder);
        if (!root.Exists || root.Parent is null || root.LinkTarget is not null) throw new IOException("Escolha uma pasta de arquivos.");
        var names = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<(string Source, string Target)>();
        var missing = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        foreach (var file in root.EnumerateFiles())
        {
            ct.ThrowIfCancellationRequested();
            missing.Remove(file.Name);
            if (names.Count > 0 && !names.Contains(file.Name) || PicturesOnly && !Pictures.Contains(file.Extension) ||
                file.Name.StartsWith("~$") || (file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || file.LinkTarget is not null) continue;
            string stem = Path.GetFileNameWithoutExtension(file.Name);
            string next = stem.Replace(Literal, "", StringComparison.OrdinalIgnoreCase);
            if (stem == next) continue;
            if (stem.StartsWith(Literal, StringComparison.OrdinalIgnoreCase)) next = next.TrimStart(' ', '-', '_', '.');
            if (stem.EndsWith(Literal, StringComparison.OrdinalIgnoreCase)) next = next.TrimEnd(' ', '-', '_', '.');
            if (string.IsNullOrWhiteSpace(next)) { skipped.Add(file.Name + " — nome ficaria vazio"); continue; }
            try { candidates.Add((file.FullName, RenameDestination.Resolve(file.FullName, next + file.Extension))); }
            catch (IOException ex) { skipped.Add(file.Name + " — " + ex.Message); }
        }
        foreach (string name in missing) skipped.Add(name + " — seleção ausente na pasta");
        // Se dois itens produzirem o mesmo nome, preserve ambos, independentemente da ordem do Explorer.
        var duplicates = candidates.GroupBy(p => p.Target, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in candidates.Where(p => duplicates.Contains(p.Target)))
            skipped.Add(Path.GetFileName(pair.Source) + " — nome repetido");
        return candidates.Where(p => !duplicates.Contains(p.Target)).ToList();
    }
}

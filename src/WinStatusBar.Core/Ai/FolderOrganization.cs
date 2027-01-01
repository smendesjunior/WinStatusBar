using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai;

/// <summary>Organização local por extensão, sem converter uma resposta livre da IA em comandos de arquivo.</summary>
public static class FolderOrganization
{
    // Aceita só um pedido direto e completo. Explicações e condições extras ficam com o modelo.
    // Verbo, escopo, destino e critério são independentes. Nunca procure só palavras soltas:
    // "exceto PDF", "só os selecionados" e outros qualificadores mudam o alcance da operação.
    internal const string Verb = @"(?:(?:(?:re)?organiz|separ|agrup|arrum)(?:e|ar?)|(?:classifi|colo)(?:que|car?)|mov[ae]|mover|distribu[ai]|distribuir|divid[ae]|dividir)";
    private const string Folder = @"pasta(?: aberta| atual| anexada)?";
    private const string Scope = @"(?:(?:(?:(?:todos )?os )?arquivos|cada arquivo)(?: (?:dessa|desta|da|nessa|nesta|na) " +
        Folder + @")?|(?:essa|esta|a|minha) " + Folder + ")";
    private const string Destination = @"(?:(?:em|para|pra) (?:as |suas |diferentes )?(?:sub)?pastas(?: separadas)?|na (?:sua |respectiva )?(?:sub)?pasta)";
    private const string Criterion = @"(?:por|pel[oa]s?|de acordo com|conforme|segundo) (?:(?:[oa]s?|suas?|cada) )?" +
        @"(?:tipos?|formatos?|extens(?:[aã]o|[oõ]es))(?: (?:de|dos|do|de cada) arquivos?)?";
    private const string Request = @"^(?:por favor,? )?(?:pode |quero que voc[eê] )?" + Verb + " " +
        "(?:" + Scope + @"(?: (?:pra|para) mim)? )?(?:" + Destination + " )?" +
        Criterion + @"(?:,? (?:por favor|pra mim|para mim))?[.!?]*$";

    internal static bool IsRequest(string text) => text.Length <= 300 && Regex.IsMatch(
        Regex.Replace(text.Trim(), @"\s+", " "), Request, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static async Task<AgentPrompt.Result> RunAsync(AgentPrompt.Options options, Action<string> onText, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!options.AllowEdits || options.Desktop is not { } execute)
            return new("Para mover arquivos, ative Editar e o controle do computador nas configurações da barra. Nada foi alterado.", null, null);

        var input = options.LocalInput ?? new LocalDesktopInput("", options.Attachments, null);
        List<string> selected = [];
        string? path = await input.ConfirmFolderAsync(ct, selected);

        if (path is null)
            return new("Não consegui confirmar uma única pasta. Anexe a pasta pelo botão + e repita o pedido. Nada foi alterado.", null, null);

        onText("Organizando por extensão em " + path + "…");
        var result = await execute(new("file", Op: "organize_by_extension", Path: path, TimeoutSeconds: 300,
            Paths: selected.Count == 0 ? null : selected.ToArray()), ct);
        DesktopAgentLoop.Trace?.Invoke("Executor: file/organize_by_extension · " + result.Outcome());
        return new(result.Text, null, null) { DesktopOutcome = result.Outcome() };
    }

    // O auxiliar recebe o caminho literal do Explorer ou do seletor, sem expandir variáveis ou redirecionar pastas.
    public static DesktopActionResult Execute(string? folder, CancellationToken ct, Func<string, bool> inUse, string[]? selection = null)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
            return new("Pasta indisponível. Nada foi alterado.", Success: false, Status: DesktopStatus.Blocked);
        var root = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
        if (root.Parent is null || root.LinkTarget is not null ||
            new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86 }.Any(f => root.FullName.Equals(Environment.GetFolderPath(f), StringComparison.OrdinalIgnoreCase)))
            return new("Escolha uma pasta de arquivos dentro desse local. Nada foi alterado.", Success: false, Status: DesktopStatus.Blocked);

        var files = root.GetFiles("*", SearchOption.TopDirectoryOnly);
        var missing = new List<string>();
        if (selection is not null)
        {
            var names = selection.ToHashSet(StringComparer.OrdinalIgnoreCase);
            files = files.Where(f => names.Contains(f.Name)).ToArray();
            names.ExceptWith(files.Select(f => f.Name));
            missing.AddRange(names);
        }
        var groups = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var reasons = new List<string>();
        int moved = 0, skipped = missing.Count, protectedFiles = 0, attempted = 0;
        bool uncertain = false, cancelled = false;
        foreach (string name in missing.Take(5)) reasons.Add($"• {name} — seleção ausente na pasta");
        void Skip(FileInfo file, string reason)
        {
            skipped++;
            if (reasons.Count < 5) reasons.Add($"• {file.Name} — {reason}");
        }
        foreach (var file in files)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 ||
                file.Name.StartsWith("~$", StringComparison.Ordinal) || file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            { if (selection is not null) Skip(file, "item protegido"); else protectedFiles++; continue; }

            string group = file.Extension.Length > 1 ? file.Extension[1..].ToUpperInvariant() : "Sem extensão";
            try
            {
                if (group != group.Trim() || Regex.IsMatch(group, @"^(CON|AUX|NUL|PRN|COM[0-9¹²³]|LPT[0-9¹²³])$"))
                { Skip(file, "extensão inválida para uma pasta"); continue; }
                var sub = new DirectoryInfo(Path.Combine(root.FullName, group));
                string destination = Path.Combine(sub.FullName, file.Name);
                if (file.LinkTarget is not null || sub.LinkTarget is not null)
                { Skip(file, "link de arquivo ou pasta"); continue; }
                if (File.Exists(sub.FullName) || File.Exists(destination) || Directory.Exists(destination))
                { Skip(file, "destino já existe"); continue; }
                // Não abra o conteúdo de arquivos sob demanda só para testar o bloqueio.
                if ((file.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint)) == 0 && inUse(file.FullName))
                { Skip(file, "arquivo em uso"); continue; }
                long length = file.Length;
                if (ct.IsCancellationRequested) { cancelled = true; break; }
                bool create = !sub.Exists;
                sub.Create();
                if (create) uncertain = true;
                if (sub.LinkTarget is not null) { Skip(file, "pasta redirecionada"); continue; }
                if (ct.IsCancellationRequested) { cancelled = true; break; }
                attempted++;
                File.Move(file.FullName, destination, overwrite: false);
                if (File.Exists(file.FullName) || new FileInfo(destination).Length != length)
                { Skip(file, "movimentação não confirmada"); continue; }
                groups[group] = groups.GetValueOrDefault(group) + 1;
                moved++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { Skip(file, "sem acesso, em uso ou destino indisponível"); }
        }
        int pending = files.Length - protectedFiles - moved - (skipped - missing.Count);
        uncertain |= attempted > moved;
        string summary = moved == 0 ? (uncertain ? "Nenhuma movimentação confirmada." : "Nenhum arquivo movido.") :
            $"Movi e conferi {moved} arquivo(s) em {groups.Count} subpasta(s) por extensão.";
        if (selection is not null) summary += $"\nSeleção original: {files.Length + missing.Count} item(ns).";
        if (cancelled) summary += $"\nInterrompido. Ainda não processados: {pending}.";
        summary += "\nPasta: " + root.FullName;
        if (groups.Count > 0) summary += "\n" + string.Join(" · ", groups.Select(g => $"{g.Key} ({g.Value})"));
        if (protectedFiles > 0) summary += $"\nPreservados {protectedFiles} arquivo(s) ocultos, de sistema ou temporários.";
        if (skipped > 0) summary += $"\nPendências ({skipped}):\n" + string.Join("\n", reasons);
        bool complete = !cancelled && skipped == 0;
        if (!complete && (uncertain || moved > 0)) summary += "\nConfira a pasta e os destinos antes de repetir.";
        return new(summary, Success: complete, Status: complete ? DesktopStatus.Done :
            moved > 0 || uncertain ? DesktopStatus.Partial : cancelled ? DesktopStatus.Cancelled : DesktopStatus.Blocked);
    }
}

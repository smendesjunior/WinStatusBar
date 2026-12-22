using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai;

/// <summary>Organização local por extensão, sem converter uma resposta livre da IA em comandos de arquivo.</summary>
public static class FolderOrganization
{
    // Aceita só um pedido direto e completo. Explicações e condições extras ficam com o modelo.
    private const string Request = @"^(?:por favor,? )?(?:pode |quero que voc[eê] )?(?:(?:re)?organiz(?:e|a|ar)|separ(?:e|a|ar)|agrup(?:e|a|ar)) " +
        @"(?:(?:(?:todos )?os )?arquivos(?: (?:dessa|desta|da) pasta)?|(?:essa|esta|a|minha) pasta(?: aberta| atual| anexada)?)" +
        @"(?: (?:pra|para) mim)? (?:em (?:sub)?pastas )?(?:por|pel[oa]|de acordo com|conforme|segundo) (?:[oa] )?" +
        @"(?:tipos?|formatos?|extens(?:[aã]o|[oõ]es))(?: (?:de|dos) arquivos?)?(?:,? por favor)?[.!?]*$";

    internal static bool IsRequest(string text) => text.Length <= 300 && Regex.IsMatch(
        Regex.Replace(text.Trim(), @"\s+", " "), Request, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static async Task<AgentPrompt.Result> RunAsync(AgentPrompt.Options options, Action<string> onText, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!options.AllowEdits || options.Desktop is not { } execute)
            return new("Para mover arquivos, ative Editar e o controle do computador nas configurações da barra. Nada foi alterado.", null, null);

        var input = options.LocalInput ?? new LocalDesktopInput("", options.Attachments, null);
        string? path = await input.ConfirmFolderAsync(ct);

        if (path is null)
            return new("Não consegui confirmar uma única pasta. Anexe a pasta pelo botão + e repita o pedido. Nada foi alterado.", null, null);

        onText("Organizando por extensão em " + path + "…");
        var result = await execute(new("file", Op: "organize_by_extension", Path: path, TimeoutSeconds: 300), ct);
        DesktopAgentLoop.Trace?.Invoke("Executor: file/organize_by_extension · " + result.Outcome());
        return new(result.Text, null, null);
    }

    // O auxiliar recebe o caminho literal do Explorer ou do seletor, sem expandir variáveis ou redirecionar pastas.
    public static DesktopActionResult Execute(string? folder, CancellationToken ct, Func<string, bool> inUse)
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
        var groups = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var reasons = new List<string>();
        int moved = 0, skipped = 0, protectedFiles = 0;
        void Skip(FileInfo file, string reason)
        {
            skipped++;
            if (reasons.Count < 5) reasons.Add($"• {file.Name} — {reason}");
        }
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 ||
                file.Name.StartsWith("~$", StringComparison.Ordinal) || file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            { protectedFiles++; continue; }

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
                ct.ThrowIfCancellationRequested();
                sub.Create();
                if (sub.LinkTarget is not null) { Skip(file, "pasta redirecionada"); continue; }
                File.Move(file.FullName, destination, overwrite: false);
                if (File.Exists(file.FullName) || new FileInfo(destination).Length != length)
                { Skip(file, "movimentação não confirmada"); continue; }
                groups[group] = groups.GetValueOrDefault(group) + 1;
                moved++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { Skip(file, "sem acesso, em uso ou destino indisponível"); }
        }
        string summary = moved == 0 ? "Nenhum arquivo movido." :
            $"Movi e conferi {moved} arquivo(s) em {groups.Count} subpasta(s) por extensão.";
        summary += "\nPasta: " + root.FullName;
        if (groups.Count > 0) summary += "\n" + string.Join(" · ", groups.Select(g => $"{g.Key} ({g.Value})"));
        if (protectedFiles > 0) summary += $"\nPreservados {protectedFiles} arquivo(s) ocultos, de sistema ou temporários.";
        if (skipped > 0) summary += $"\nPendências ({skipped}):\n" + string.Join("\n", reasons);
        return new(summary, Success: skipped == 0, Status: skipped == 0 ? DesktopStatus.Done :
            moved == 0 ? DesktopStatus.Blocked : DesktopStatus.Partial);
    }
}

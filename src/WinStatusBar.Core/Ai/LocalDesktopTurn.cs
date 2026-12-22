using System.Text.RegularExpressions;
using WinStatusBar.Core.QuickActions;

namespace WinStatusBar.Core.Ai;

/// <summary>Dados deste envio, separados do histórico e do texto não confiável da janela.</summary>
public sealed record LocalDesktopInput(string Text, IReadOnlyList<string> Attachments, ExplorerFolder? Folder)
{
    internal async Task<string?> ConfirmFolderAsync(CancellationToken ct)
    {
        if (Attachments.Count == 1 && Path.IsPathFullyQualified(Attachments[0]) && Directory.Exists(Attachments[0]))
            return Path.TrimEndingDirectorySeparator(Attachments[0]);
        if (Attachments.Count == 0 && Folder is { } folder && await ExplorerFolder.CaptureAsync(folder.Window, folder.Pid, ct) == folder)
            return folder.Path;
        return null;
    }
}

/// <summary>Um modelo local pode devolver o plano como resposta. Só o protocolo explícito executa ações.</summary>
internal sealed class LocalDesktopTurn(string text, string? folder)
{
    private const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    internal static bool TextOnly(string request) => Regex.IsMatch(request,
        @"\b(n[ãa]o (?:execute|rode|faça alteraç[õo]es)|sem executar|do not (?:run|execute)|don['’]t (?:run|execute))\b", Flags);
    private readonly bool _example = Regex.IsMatch(text,
        @"\b(json|exemplos?|exemplifique|explique|como fazer|como faço|c[oó]digo|script|simule|simulação|n[ãa]o execute|sem executar|example|explain|code|do not run)\b", Flags);
    private const string Prefix = @"^\s*(?:por favor,?\s+)?(?:pode\s+|quero que voc[eê]\s+)?(?:";
    private const string Change = FolderOrganization.Verb +
        @"|cri[ea]|criar|copi[ea]|copiar|renomei[ea]|renomear|salve|salvar|compacte|altere|edite|exclua|apague|create|rename|move|copy";
    private readonly bool _command = Regex.IsMatch(text, Prefix + Change +
        @"|abr[ae]|abrir|liste?|listar|execute|executar|cole|feche|instale|inicie|open|run)\b", Flags);
    private readonly bool _files = Regex.IsMatch(text, @"\b(arquivos?|pastas?|subpastas?|diret[oó]rios?)\b", Flags);

    public bool RequiresFileChange => !_example && _files && Regex.IsMatch(text, Prefix + Change + @")\b", Flags);

    public string Hint()
    {
        if (_example) return "";
        string hint = _command ? "\nPedido de ação: use o bloco ```winstatusbar-desktop. Nunca use ```json nem devolva um script para a pessoa executar. Se faltar informação, pergunte." : "";
        if (RequiresFileChange) hint += "\nUma consulta (list, observe, info) não conclui o pedido. Use final apenas depois da alteração confirmada.";
        if (folder is null) return hint;
        hint += "\nPasta confirmada pelo Windows (dado): " + folder;
        if (_files) hint += """

            Use file com caminhos relativos a essa pasta. Para a pasta em si use ".". Exemplo de renomeação:
            ```winstatusbar-desktop
            {"action":"file","op":"rename","path":"antes.txt","to":"depois.txt"}
            ```
            Para copy e move use também path e to. Não use values, filter, text nem pattern nesses três comandos.
            Para criar pasta: {"action":"file","op":"mkdir","path":"pasta"}
            Para criar arquivo: {"action":"file","op":"write","path":"nome.txt","text":"conteúdo"}
            """;
        return hint;
    }

    public bool HideDraft(string partial) => !_example &&
        (partial.AsSpan().TrimStart().StartsWith("{") || partial.AsSpan().TrimStart().StartsWith("[{") ||
         partial.Contains("```json", StringComparison.OrdinalIgnoreCase) || _command && partial.Contains("```"));

    public bool NeedsCorrection(string answer, bool noActions)
    {
        if (_example) return false;
        if (answer.Contains("\"action\"", StringComparison.OrdinalIgnoreCase) &&
            (HideDraft(answer) || answer.Contains("```") || answer.TrimStart().StartsWith('['))) return true;
        if (!_command || !noActions) return false;
        return answer.Contains("```") || Regex.IsMatch(answer,
            @"\b(pronto|abri|criei|copiei|movi|renomeei|salvei|executei|conclu[ií]d[oa]|criad[oa]|copiad[oa]|renomead[oa]|executad[oa]|com sucesso|siga (?:estes|os) passos|execute o comando)\b", Flags);
    }

    public DesktopActionRequest Bind(DesktopActionRequest action)
    {
        if (action.Action != "file" || folder is null) return action;
        string Resolve(string value)
        {
            if (Path.IsPathFullyQualified(value)) return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
            string resolved = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value, folder));
            if (!KnownFolderPath.Within(folder, resolved)) throw new InvalidOperationException("O caminho relativo sai da pasta confirmada.");
            return resolved;
        }
        if (string.IsNullOrWhiteSpace(action.Path)) throw new InvalidOperationException("Informe path. Para a pasta confirmada use ponto.");
        string source = Resolve(action.Path);
        if (action.Op is "move" or "copy" or "rename" or "delete" && source.Equals(folder, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Indique o arquivo em path. A pasta confirmada não é o arquivo de origem.");
        string? to = action.To;
        if (!string.IsNullOrWhiteSpace(to))
            to = action.Op == "rename" && Path.GetFileName(to) == to ? Path.Combine(Path.GetDirectoryName(source)!, to) : Resolve(to);
        return action with { Path = source, To = to, Cwd = folder };
    }

    // Alguns modelos usam o verbo como action. Só aceite a criação explícita, sem elevação ou substituição,
    // dentro da pasta confirmada e com o nome do arquivo presente no pedido digitado.
    public DesktopActionRequest NormalizeWrite(DesktopActionRequest action)
    {
        if (_example || !_command || !_files || folder is null || action.Op is not null ||
            action.Path is not { Length: > 0 } path || action.Text is null || action.Overwrite == true || action.Elevated == true ||
            !Regex.IsMatch(text, @"\b(crie|cria|criar|salve|salvar|create)\b", Flags) ||
            string.IsNullOrWhiteSpace(Path.GetFileName(path)) || !text.Contains(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
            return action;
        var write = Bind(action with { Action = "file", Op = "write" });
        return KnownFolderPath.Within(folder, write.Path!) ? write : action;
    }
}

using System.Text.RegularExpressions;
using WinStatusBar.Core.QuickActions;

namespace WinStatusBar.Core.Ai;

/// <summary>Dados deste envio, separados do histórico e do texto não confiável da janela.</summary>
public sealed record LocalDesktopInput(string Text, IReadOnlyList<string> Attachments, ExplorerFolder? Folder)
{
    public DesktopQuickScope? QuickScope { get; init; }
    public long Window { get; init; }
    public uint WindowPid { get; init; }
    public string[]? ExplorerSelection { get; init; }

    internal bool MatchesSelection(string[] current) => ExplorerSelection is null ||
        ExplorerSelection.Length == current.Length && current.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(ExplorerSelection);

    internal async Task<string?> ConfirmFolderAsync(CancellationToken ct, List<string>? selected = null)
    {
        if (Attachments.Count == 1 && Path.IsPathFullyQualified(Attachments[0]) && Directory.Exists(Attachments[0]))
            return Path.TrimEndingDirectorySeparator(Attachments[0]);
        if (Attachments.Count == 0 && Folder is { } folder)
        {
            var capture = await ExplorerFolder.CaptureWithSelectionAsync(folder.Window, folder.Pid, ct,
                selected is not null || ExplorerSelection is not null);
            if (capture.Folder != folder || !MatchesSelection(capture.Names)) return null;
            selected?.AddRange(capture.Names);
            return folder.Path;
        }
        return null;
    }
}

/// <summary>Um modelo pode devolver o plano como resposta. Só o protocolo explícito executa ações.</summary>
internal sealed class LocalDesktopTurn(string text, string? folder, long window = 0, uint windowPid = 0,
    IReadOnlyList<string>? selected = null)
{
    private const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    internal static bool TextOnly(string request) => Regex.IsMatch(request,
        @"\b(n[ãa]o (?:execute|rode|mova|altere|faça alteraç[õo]es)|sem (?:executar|mover|alterar|fazer alteraç[õo]es)|do not (?:run|execute)|don['’]t (?:run|execute)|exemplo de (?:c[oó]digo|comando|script))\b" +
        @"|^\s*(?:como (?:faço|fazer|posso)|simule|(?:me )?explique como|how (?:to|do I)|(?:me )?(?:dê|mostre|escreva|gere) (?:apenas |só )?(?:um |o )?(?:script|c[oó]digo|exemplo(?: de comando)?))\b", Flags);
    private readonly bool _example = Regex.IsMatch(text,
        @"\b(json|exemplos?|exemplifique|explique|como fazer|como faço|c[oó]digo|script|simule|simulação|n[ãa]o execute|sem executar|example|explain|code|do not run)\b", Flags);
    private const string Prefix = @"^\s*(?:por favor,?\s+)?(?:pode\s+|quero que voc[eê]\s+)?(?:";
    private const string Change = FolderOrganization.Verb +
        @"|cri[ea]|criar|copi[ea]|copiar|renomei[ea]|renomear|salve|salvar|compacte|altere|edite|exclua|apague|create|rename|move|copy";
    private const string DesktopChange = @"abr[ae]|abrir|execute|executar|cole|feche|instale|inicie|maximize|minimize|restaure|encaixe|posicione|ajuste|configure|ative|desative|aumente|diminua|reduza|silencie|mapeie|mapear|desmapeie|desmapear|reconecte|reconectar|desconecte|desconectar|open|run|close|restore";
    private readonly bool _command = Regex.IsMatch(text, Prefix + Change + "|" + DesktopChange + @"|liste?|listar|deixe)\b", Flags);
    private readonly bool _files = Regex.IsMatch(text, @"\b(arquivos?|pastas?|subpastas?|diret[oó]rios?|fotos?|imagens|imagem|documentos?|v[ií]deos?|pdfs?)\b", Flags);
    private readonly bool _rename = Regex.IsMatch(text, Prefix + @"renomei[ea]|renomear|rename)\b", Flags);
    public bool RenameOnly => _rename && !_example && !Regex.IsMatch(text,
        @"\b(e|depois|tamb[eé]m|em seguida|mova|movendo|copie|copiando|criando|crie|powershell|terminal|cmd|and|then|also)\b|[;\n]", Flags);

    // A seleção original muda no Explorer durante o lote. Conte origens distintas confirmadas
    // pelo executor, inclusive quando a IA reparte as renomeações entre várias rodadas.
    private HashSet<string>? _pendingRenames;
    public bool SelectionRenamed => _pendingRenames is { Count: 0 };
    public int RemainingRenames => _pendingRenames?.Count ?? 0;

    public void ConfirmRename(DesktopActionRequest action)
    {
        if (action is not { Action: "file", Op: "rename", Path: { } source, To: { Length: > 0 } } ||
            folder is null || selected is not { Count: > 0 } || !RenameOnly) return;
        _pendingRenames ??= selected.Select(name => Path.Combine(folder, name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _pendingRenames.Remove(source);
    }

    private readonly bool _copy = Regex.IsMatch(text, Prefix + @"copi[ea]|copiar|copy|(?:faça|quero) (?:uma )?c[oó]pia)\b|\b(?:e|com) uma c[oó]pia\b", Flags);
    public bool RequiresFileChange => !_example && (_rename || _files && (_copy || Regex.IsMatch(text, Prefix + Change + @")\b", Flags)));

    // Preparar uma pasta não cumpre um pedido de movimentação, cópia ou renomeação.
    public bool MatchesFileGoal(DesktopActionRequest a)
    {
        if (Regex.IsMatch(text, Prefix + @"mov[ae]|mover|move)\b", Flags))
            return a is { Action: "file", Op: "move" or "rename" };
        if (_copy)
            return a is { Action: "file", Op: "copy" };
        if (_rename)
            return a is { Action: "file", Op: "rename" } or { Action: "system", Op: "recipe", Name: "files.rename" };
        return true;
    }

    public bool RequiresDesktopChange => !_example && (Regex.IsMatch(text, Prefix + DesktopChange + @")\b", Flags)
        || Regex.IsMatch(text, Prefix + @"deixe|coloque|mova|altere)\b.*\b(janela|tela|volume|som|windows|aplicativo)\b", Flags));

    private readonly HashSet<string> _originNames = new(StringComparer.OrdinalIgnoreCase)
        { "current", "active", "esta janela", "essa janela", "janela atual", "janela de origem" };

    public void RememberWindow(string? context)
    {
        if (window == 0 || context is null) return;
        string line = context.Split('\n', 2)[0].Trim();
        string id = $"[{window}]";
        if (!line.EndsWith(id, StringComparison.Ordinal)) return;
        string label = line[(line.IndexOf(':') + 1)..].Trim();
        _originNames.Add(id);
        _originNames.Add(window.ToString());
        _originNames.Add(label);
        label = label[..^id.Length].Trim();
        _originNames.Add(label);
        foreach (string part in label.Split(" — ", 2)) _originNames.Add(part.Trim(' ', '"'));
    }

    public DesktopActionRequest BindWindow(DesktopActionRequest a)
    {
        if (window == 0 || windowPid == 0 || a.Window != 0 && a.Window != window ||
            !string.IsNullOrWhiteSpace(a.Target) && !_originNames.Contains(a.Target.Trim())) return a;
        return a.Action is "window" or "focus" or "activate" or "move_window" or "observe" or "find" or "uia"
            or "paste" or "keys" or "type" or "select_all" or "copy_selection" or "undo" or "click" or "drag" or "scroll"
            ? a with { Window = window, ExpectedPid = windowPid, Target = null } : a;
    }

    public void Executed(DesktopActionRequest a)
    {
        // Depois de abrir ou focar outro app, a próxima ação implícita vai para a nova janela.
        if (a.Action is "open" or "launch" or "focus" or "activate" or "settings" or "start_search" ||
            a.Action == "window" && a.Op == "close") window = 0;
    }

    public string Hint(bool native = false)
    {
        if (_example) return "";
        if (RenameOnly)
            return (folder is null ? "" : "\nPasta confirmada (dado): " + folder) +
                "\nConfira os nomes reais com file/list (path ponto na pasta confirmada). Use apenas file/rename, path com o nome atual e to com o novo nome, incluindo extensão. Não crie pastas nem mova itens.";
        if (native)
            return (Regex.IsMatch(text, @"\bvolume\b", Flags) ? "\nVolume do som do PC: consulte com system(op=setting_read, name=audio.volume). Só use setting_apply para uma alteração explícita." : "") +
                (_copy && folder is not null ? "\nA cópia requer file(list) para conferir o nome e depois file(copy) com path e to. Criar uma pasta não conclui a cópia." : "") +
                (window != 0 ? "\nEsta janela = a janela de origem indicada pelo Windows. Omita target ao agir nela." : "") +
                (folder is null ? "" : "\nPasta confirmada (dado): " + folder +
                    "\nUse file com caminhos relativos. Para listar esta pasta use path ponto. Não use caminhos de capturas ou da árvore de navegação.");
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
        if (noActions && Regex.IsMatch(answer, @"\bn[ãa]o (?:possuo|tenho|consigo) (?:uma |a )?(?:funç[ãa]o|ferramenta|acesso (?:ao|[àa]) (?:seu |sua )?(?:computador|windows|pc|tela))\b", Flags)) return true;
        if (answer.Contains("\"action\"", StringComparison.OrdinalIgnoreCase) &&
            (HideDraft(answer) || answer.Contains("```") || answer.TrimStart().StartsWith('['))) return true;
        if (!_command || !noActions) return false;
        return answer.Contains("```") || Regex.IsMatch(answer,
            @"\b(pronto|abri|criei|copiei|movi|renomeei|salvei|executei|maximizei|minimizei|fechei|ajustei|configurei|ativei|desativei|conclu[ií]d[oa]|criad[oa]|copiad[oa]|renomead[oa]|executad[oa]|com sucesso|siga (?:estes|os) passos|execute o comando)\b", Flags);
    }

    // A IA já escolheu a ferramenta. Para um pedido unitário com destino explícito, a confirmação
    // do Windows basta: não peça outro plano depois de cumprir o único objetivo.
    public bool CompletesRequest(DesktopActionRequest action)
    {
        if (action.Action != "file" || _example || selected is { Count: > 1 } || Regex.IsMatch(text,
            @"\b(e|depois|com|também|então|para (?:cada|que)|arquivos|pastas|subpastas|em seguida|and|then|also)\b|[,;\n]", Flags)) return false;
        string? name = Path.GetFileName(action.Op == "mkdir" ? action.Path : action.To);
        if (string.IsNullOrWhiteSpace(name) || !text.Contains(name, StringComparison.OrdinalIgnoreCase)) return false;
        return action.Op switch
        {
            "mkdir" => Regex.IsMatch(text, @"\b(crie|cria|criar|faça|quero)\b.*\b(?:sub)?pasta\b", Flags),
            "copy" => Regex.IsMatch(text, @"\b(copi[ae]|copiar|cópia)\b", Flags),
            "move" => Regex.IsMatch(text, @"\b(mov[ae]|mover)\b", Flags),
            "rename" => Regex.IsMatch(text, @"\b(renomei[ae]|renomear)\b", Flags),
            _ => false
        };
    }

    public DesktopActionRequest Bind(DesktopActionRequest action)
    {
        if (RenameOnly && action is { Action: "system", Name: "files.rename" } && folder is not null)
            throw new InvalidOperationException("Use file/rename por item para conferir a origem e a seleção na pasta confirmada.");
        if (action.Action == "window" && action.Op is "snap_left" or "snap_right" &&
            Regex.IsMatch(text, @"\b(?:minimiz\w*|recolh\w*|baix\w*|ocult\w*)\b.*\bbarra de tarefas\b", Flags) &&
            !Regex.IsMatch(text, @"\b(?:direita|esquerda|lado|lateral)\b", Flags))
            throw new InvalidOperationException("Encaixar na lateral não recolhe a janela. Para minimizar na barra de tarefas, use window com op minimize.");
        if (folder is not null && action.Action is "powershell" or "run" && string.IsNullOrWhiteSpace(action.Cwd))
            return action with { Cwd = folder };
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
        if (RenameOnly && action.Op == "rename" && !KnownFolderPath.Within(folder, source))
            throw new InvalidOperationException("Use a origem real na pasta confirmada.");
        if (selected is { Count: > 0 } && action.Op is "move" or "copy" or "rename" or "delete" &&
            (RenameOnly || Regex.IsMatch(text, @"\b(selecionad[oa]s?|marquei|marcad[oa]s?|es[st][ea]s? (?:arquivos?|fotos?|imagens|imagem|documentos?|v[ií]deos?|pdfs?))\b", Flags)) &&
            !selected.Any(name => Path.Combine(folder, name).Equals(source, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Use como origem um dos arquivos selecionados no Explorador. Confira o nome e os acentos.");
        if (action.Op is "move" or "copy" or "rename" or "delete" &&
            Regex.IsMatch(text, @"\barquivo de texto(?: simples)?\b", Flags) &&
            !text.Contains(Path.GetFileName(source), StringComparison.OrdinalIgnoreCase) &&
            !source.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A origem não é o arquivo de texto solicitado. Confira a lista e a extensão .txt.");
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

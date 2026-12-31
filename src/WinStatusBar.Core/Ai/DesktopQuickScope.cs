using WinStatusBar.Core.QuickActions;

namespace WinStatusBar.Core.Ai;

/// <summary>O alvo vem do menu Ações. Não é desserializado do plano proposto pelo modelo.</summary>
public sealed class DesktopQuickScope
{
    private readonly long window;
    private readonly uint pid;
    private readonly bool writes;
    private readonly string[] inputs;
    private readonly HashSet<string> outputs = new(StringComparer.OrdinalIgnoreCase);

    public DesktopQuickScope(QuickAction action, QuickTarget target)
    {
        bool filesOnly = ActionCatalog.FilesOnly(action);
        window = filesOnly ? 0 : target.Window.ToInt64();
        pid = filesOnly ? 0 : target.Pid;
        writes = action.Writes;
        inputs = filesOnly || action.Group is "PowerPoint" or ActionCatalog.Personal
            ? target.Files.Select(Path.GetFullPath).ToArray() : [];
    }

    internal const string Instructions = """
        Esta ação rápida está restrita ao alvo indicado no pedido. Use somente as ferramentas delimitadas da barra.
        Para arquivos selecionados use file/read, info, exists, copy ou write em arquivo novo na mesma pasta.
        Para a janela de origem, omita target. Use find, copy_selection ou uia/fill em um campo identificado.
        Não use comandos, outros aplicativos, publicação, envio, substituição de arquivo ou elevação.
        Se a tarefa exigir acesso adicional, informe a limitação e deixe o original intacto.
        """;

    private static InvalidOperationException Outside() => new(
        "A operação sai do alvo ou das permissões desta ação rápida. Preserve os originais. Abra uma nova tarefa para outro destino.");

    public DesktopActionRequest Bind(DesktopActionRequest request)
    {
        if (request.Elevated == true || request.Overwrite == true || request.Arguments is not null
            || request.Paths is not null || request.Url is not null || request.Application is not null
            || !string.IsNullOrEmpty(request.Target) || request.Window != 0 && request.Window != window
            || request.ExpectedPid != 0 && request.ExpectedPid != pid)
            throw Outside();
        if (request.Action == "file") return FileRequest(request);
        if (window == 0 || pid == 0) throw Outside();
        if (request.Action is "find" or "copy_selection" ||
            writes && request is { Action: "uia", ControlAction: "fill", Text: not null }
                && (request.ControlId is not null || !string.IsNullOrWhiteSpace(request.Name)))
            return request with { Window = window, ExpectedPid = pid };
        throw Outside();
    }

    private DesktopActionRequest FileRequest(DesktopActionRequest request)
    {
        if (inputs.Length == 0 || request.Path is not { Length: > 0 } path) throw Outside();
        var firstFolder = Path.GetDirectoryName(inputs[0]) ?? throw Outside();
        if (Path.IsPathRooted(path) && !Path.IsPathFullyQualified(path)) throw Outside();
        string source = Path.GetFullPath(path, firstFolder);
        bool input = inputs.Contains(source, StringComparer.OrdinalIgnoreCase);
        if (request.Op is "read" or "info" or "exists" && (input || outputs.Contains(source)))
            return request with { Path = source, To = null, Cwd = null };
        if (!writes || request.Op is not ("copy" or "write")) throw Outside();
        bool copy = request.Op == "copy";
        if (copy && (!input || string.IsNullOrWhiteSpace(request.To))) throw Outside();
        string folder = copy ? Path.GetDirectoryName(source) ?? throw Outside() : firstFolder;
        string dest = copy ? Path.GetFullPath(request.To!, folder) : source;
        if (!folder.Equals(Path.GetDirectoryName(dest), StringComparison.OrdinalIgnoreCase)
            || inputs.Contains(dest, StringComparer.OrdinalIgnoreCase) || outputs.Contains(dest)) throw Outside();
        try { FileMediaActions.CheckName(Path.GetFileName(dest)); }
        catch (IOException) { throw Outside(); }
        // Não criar arquivos de inicialização, atalhos ou scripts em resposta a dados lidos da seleção.
        string extension = Path.GetExtension(dest).ToLowerInvariant();
        if (copy ? !extension.Equals(Path.GetExtension(source), StringComparison.OrdinalIgnoreCase)
            : extension is not (".txt" or ".md" or ".srt" or ".vtt" or ".csv" or ".json" or ".xml" or ".tsv"))
            throw Outside();
        if (Path.Exists(dest)) throw Outside();
        return request with { Path = source, To = copy ? dest : null, Cwd = null, Overwrite = false };
    }

    internal void Confirm(DesktopActionRequest request)
    {
        if (request is { Action: "file", Op: "write" or "copy" })
            outputs.Add(request.Op == "write" ? request.Path! : request.To!);
    }
}

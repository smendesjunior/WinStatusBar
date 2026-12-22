using WinStatusBar.Core.Ai;
using Xunit;

namespace WinStatusBar.Tests;

public class LocalDesktopTests
{
    private const string Request = "organize essa pasta pra mim de acordo com formato dos arquivos";
    private const string WrongFence = "```json\n{\"plan\":[\"mover\"],\"steps\":[{\"action\":\"file\",\"op\":\"move\",\"path\":\"inventado\",\"text\":\"foto.jpg\",\"filter\":\".jpg\"}],\"final\":\"Pronto\"}\n```";

    [Fact]
    public async Task MissingFolderNeverUsesChatCacheOrAWindowTitle()
    {
        var options = new AgentPrompt.Options([], false, true, null, [], WorkDir: Path.GetTempPath(),
            Desktop: (_, _) => Task.FromResult(new DesktopActionResult("Título: OneDrive")));
        var result = await AgentPrompt.RunAsync(AgentPrompt.Target.Local, Request, null, null, null, options, _ => {}, default);
        Assert.Contains("anexe", result.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MoveCannotUseTextAndFilterToSelectFilesInsideAFolder()
    {
        Assert.Throws<InvalidOperationException>(() => DesktopAgentLoop.Parse(WrongFence.Replace("```json", "```winstatusbar-desktop")));
        Assert.Null(DesktopAgentLoop.Parse(WrongFence));
    }

    [Fact]
    public async Task JsonRequestedAsAnExampleStaysText()
    {
        var result = await DesktopAgentLoop.RunAsync("Mostre um exemplo de plano em JSON", AgentPrompt.Options.None,
            (_, o, _, _) => o.History.Count == 0 ? Task.FromResult(new AgentPrompt.Result(WrongFence, null, null))
                : throw new Exception("An example must not be submitted for execution"),
            (r, _) => r.Action == "context" ? Task.FromResult(new DesktopActionResult("OK")) : throw new Exception(),
            _ => {}, default, local: true);
        Assert.Equal(WrongFence, result.Text);
    }

    [Fact]
    public async Task ExplicitDoNotRunNeverDispatchesEvenAMarkedExample()
    {
        var result = await DesktopAgentLoop.RunAsync("Mostre um exemplo de comando, não execute.", AgentPrompt.Options.None,
            (_, _, _, _) => Task.FromResult(new AgentPrompt.Result("```winstatusbar-desktop\n{\"action\":\"list_windows\"}\n```", null, null)),
            (r, _) => r.Action == "context" ? Task.FromResult(new DesktopActionResult("OK")) : throw new Exception(),
            _ => {}, default, local: true);
        Assert.Contains("list_windows", result.Text);
        Assert.DoesNotContain("winstatusbar-desktop", result.Text);
    }

    [Fact]
    public void InvalidCommandsNeverPassAnInternalOperationToTheHelper()
    {
        Assert.Throws<InvalidOperationException>(() => DesktopAgentLoop.Parse("```winstatusbar-desktop\n{\"op\":\"move\"}\n```"));
        Assert.Throws<InvalidOperationException>(() => DesktopAgentLoop.Parse("```winstatusbar-desktop\n{\"action\":\"file\",\"op\":\"organize_by_extension\"}\n```"));
    }

    [Theory]
    [InlineData("Crie uma pasta Fotos", "```powershell\nmkdir Fotos\n```")]
    [InlineData("Abra a calculadora", "Abri a calculadora.")]
    [InlineData("Copie esta frase para a área de transferência", "Aqui está o código:\n```python\nprint(1)\n```")]
    [InlineData("Liste os arquivos", "Plano:\n```json\n[{\"action\":\"file\",\"op\":\"list\"}]\n```")]
    [InlineData("Renomeie a foto", "```\n{\"action\":\"file\",\"op\":\"rename\"}\n```")]
    [InlineData("Minimize essa janela", "Pronto, minimizei a janela.")]
    [InlineData("Ajuste o volume do Windows para 40%", "Abra as Configurações e siga estes passos.")]
    [InlineData("Deixe essa janela na metade esquerda da tela", "Já movi a janela.")]
    public async Task InstructionsAndClaimsWithoutAnActionNeverCountAsExecution(string request, string reply)
    {
        var result = await DesktopAgentLoop.RunAsync(request, AgentPrompt.Options.None,
            (_, _, _, _) => Task.FromResult(new AgentPrompt.Result(reply, null, null)),
            (r, _) => r.Action == "context" ? Task.FromResult(new DesktopActionResult("OK")) : throw new Exception(),
            _ => {}, default, local: true);
        Assert.Contains("Nenhuma operação", result.Text);
        Assert.DoesNotContain(reply, result.Text);
    }

    [Fact]
    public async Task InspectingWindowsDoesNotFinishAWindowCommand()
    {
        int rounds = 0;
        var executed = new List<string>();
        await DesktopAgentLoop.RunAsync("Maximize essa janela", AgentPrompt.Options.None,
            (_, _, _, _) => Task.FromResult(new AgentPrompt.Result(++rounds switch {
                1 => "```winstatusbar-desktop\n{\"steps\":[{\"action\":\"list_windows\"}],\"final\":\"Pronto\"}\n```",
                2 => "```winstatusbar-desktop\n{\"action\":\"window\",\"op\":\"maximize\"}\n```",
                _ => "ok"
            }, null, null)),
            (r, _) => { executed.Add(r.Action); return Task.FromResult(new DesktopActionResult("ok")); },
            _ => {}, default, local: true);
        Assert.Contains("window", executed);
    }

    [Fact]
    public async Task FileActionsStayRelativeToAnExplicitFolderAcrossRetries()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var options = new AgentPrompt.Options([dir.FullName], false, true, null, []);
            DesktopActionRequest? action = null;
            await DesktopAgentLoop.RunAsync("Renomeie alpha.txt para resumo.txt nesta pasta", options,
                (_, o, _, _) => Task.FromResult(new AgentPrompt.Result(o.History.Count == 0 ? WrongFence :
                    "```winstatusbar-desktop\n{\"steps\":[{\"action\":\"file\",\"op\":\"rename\",\"path\":\"alpha.txt\",\"to\":\"resumo.txt\"}],\"final\":\"OK\"}\n```", null, null)),
                (r, _) => { if (r.Action != "context") action = r; return Task.FromResult(new DesktopActionResult("OK")); },
                _ => {}, default, local: true);
            Assert.Equal(Path.Combine(dir.FullName, "alpha.txt"), action?.Path);
            Assert.Equal(Path.Combine(dir.FullName, "resumo.txt"), action?.To);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task LocalWriteShorthandRequiresAnExplicitActionBlockAndAnAttachedFolder()
    {
        var dir = Directory.CreateTempSubdirectory();
        const string write = "```winstatusbar-desktop\n{\"action\":\"write\",\"path\":\"nota.txt\",\"text\":\"teste\"}\n```";
        try
        {
            DesktopActionRequest? actual = null;
            await DesktopAgentLoop.RunAsync("Crie um arquivo nota.txt com o texto teste nesta pasta.",
                new AgentPrompt.Options([dir.FullName], false, true, null, []),
                (_, o, _, _) => Task.FromResult(new AgentPrompt.Result(o.History.Count == 0 ? write : "OK", null, null)),
                (r, _) => { if (r.Action != "context") actual = r; return Task.FromResult(new DesktopActionResult("OK")); },
                _ => {}, default, local: true);
            Assert.NotNull(actual);
            Assert.Equal("file", actual.Action);
            Assert.Equal("write", actual.Op);
            Assert.Equal("teste", actual.Text);
            Assert.Equal(Path.Combine(dir.FullName, "nota.txt"), actual.Path);
            Assert.Equal(actual.Path, KnownFolderPath.ForAction(actual.Path!, actual.Cwd));
            Assert.Throws<InvalidOperationException>(() => DesktopAgentLoop.Parse(write));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void BoundFolderKeepsLiteralNamesAndRejectsRelativeEscapes()
    {
        var turn = new LocalDesktopTurn("Crie uma pasta", @"D:\dados");
        var command = turn.Bind(new("file", Op: "mkdir", Path: "%USERNAME%"));
        Assert.Equal(@"D:\dados\%USERNAME%", KnownFolderPath.ForAction(command.Path!, command.Cwd));
        Assert.Throws<InvalidOperationException>(() => turn.Bind(new("file", Op: "mkdir", Path: @"..\dados2")));
        Assert.Throws<InvalidOperationException>(() => turn.Bind(new("file", Op: "move", Path: ".", To: "Fotos")));
    }

    [Fact]
    public async Task RepeatedFailuresCannotBeReportedAsCompleted()
    {
        int rounds = 0;
        var result = await DesktopAgentLoop.RunAsync("Copie a foto", AgentPrompt.Options.None, (_, _, _, _) =>
            Task.FromResult(new AgentPrompt.Result(++rounds <= 3 ?
                "```winstatusbar-desktop\n{\"action\":\"file\",\"op\":\"copy\",\"path\":\"foto.png\",\"to\":\"copia.png\"}\n```" : "Feito", null, null)),
            (r, _) => Task.FromResult(r.Action == "context" ? new DesktopActionResult("OK") : new DesktopActionResult("Origem ausente", Success:false)),
            _ => {}, default, local: true);
        Assert.Contains("Origem ausente", result.Text);
        Assert.True(rounds <= 2);
    }

    [Theory]
    [InlineData(Request)]
    [InlineData("coloque os arquivos dessa pasta de acordo com extensão dos arquivos")]
    [InlineData("Por favor, distribua os arquivos em subpastas por extensão.")]
    [InlineData("Mova os arquivos desta pasta para pastas de acordo com o formato")]
    [InlineData("Colocar cada arquivo na sua pasta conforme a extensão")]
    [InlineData("separe em pastas por tipo de arquivo")]
    [InlineData("Organize os arquivos por extensão, por favor")]
    [InlineData("Organize por extensão")]
    [InlineData("Separe os arquivos da pasta aberta por tipo")]
    [InlineData("Reorganize esta pasta por tipo de arquivo.")]
    [InlineData("separe os arquivos desta pasta por extensão")]
    [InlineData("Organizar a pasta de acordo com o formato dos arquivos")]
    [InlineData("Organize os arquivos dessa pasta de acordo com a extensão")]
    public async Task LocalCommandUsesActualFilesAndVerifiesResults(string text)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string FileAt(string name) => Path.Combine(dir.FullName, name);
            File.WriteAllText(FileAt("a.Pdf"), "primeiro");
            File.WriteAllText(FileAt("b.pdf"), "segundo");
            File.WriteAllText(FileAt("sem"), "terceiro");
            Directory.CreateDirectory(FileAt("antiga"));
            File.WriteAllText(FileAt(@"antiga\foto.png"), "original");
            File.WriteAllText(FileAt("desktop.ini"), "sistema");
            var options = new AgentPrompt.Options(["contexto.png", dir.FullName], false, true, null, [],
                Desktop: (r, ct) => Task.FromResult(r.Op == "organize_by_extension"
                    ? FolderOrganization.Execute(r.Path, ct, _ => false) : new DesktopActionResult("ação inesperada", Success:false)))
                { LocalInput = new(text, [dir.FullName], null) };
            var result = await AgentPrompt.RunAsync(AgentPrompt.Target.Local, text + "\n[Contexto: dados]", null, null, null, options, _ => {}, default);
            Assert.Null(result.Error);
            Assert.Contains("PDF (2)", result.Text);
            Assert.Equal("primeiro", File.ReadAllText(FileAt(@"PDF\a.Pdf")));
            Assert.Equal("segundo", File.ReadAllText(FileAt(@"PDF\b.pdf")));
            Assert.Equal("terceiro", File.ReadAllText(FileAt(@"Sem extensão\sem")));
            Assert.False(File.Exists(FileAt("a.Pdf")));
            Assert.Equal("original", File.ReadAllText(FileAt(@"antiga\foto.png")));
            Assert.Equal("sistema", File.ReadAllText(FileAt("desktop.ini")));
            Assert.Contains("Nenhum", FolderOrganization.Execute(dir.FullName, default, _ => false).Text);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("como organizar a pasta por tipo?")]
    [InlineData("não organize essa pasta por extensão")]
    [InlineData("organize essa pasta por tipo exceto pdf")]
    [InlineData("exemplo de código para organizar essa pasta por tipo")]
    [InlineData("execute")]
    [InlineData("coloque os arquivos dessa pasta por extensão sem mover os originais")]
    [InlineData("coloque os arquivos dessa pasta por extensão menos os do Revit")]
    [InlineData("coloque os arquivos dessa pasta por extensão e depois apague as pastas vazias")]
    [InlineData("coloque apenas os arquivos selecionados em pastas por extensão")]
    [InlineData("coloque os arquivos dessa pasta por extensão na pasta backup")]
    public void IndirectOrQualifiedRequestsDoNotTriggerAutomaticMoves(string text)
        => Assert.False(FolderOrganization.IsRequest(text));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task AWindowObservationCannotCompleteAFileChange(bool recover, bool mkdirFirst)
    {
        const string observe = "```winstatusbar-desktop\n{\"steps\":[{\"action\":\"observe\"}],\"final\":\"Iniciando observação\"}\n```";
        const string move = "```winstatusbar-desktop\n{\"steps\":[{\"action\":\"file\",\"op\":\"move\",\"path\":\"a.pdf\",\"to\":\"b.pdf\"}],\"final\":\"Movido\"}\n```";
        const string mkdir = "```winstatusbar-desktop\n{\"action\":\"file\",\"op\":\"mkdir\",\"path\":\"PDF\"}\n```";
        const string list = "```winstatusbar-desktop\n{\"action\":\"file\",\"op\":\"list\",\"path\":\".\"}\n```";
        int calls = mkdirFirst ? -1 : 0, attempts = 0;
        var result = await DesktopAgentLoop.RunAsync("Mova o arquivo a.pdf para b.pdf", AgentPrompt.Options.None,
            (_, _, _, _) => Task.FromResult(new AgentPrompt.Result(++calls switch
            {
                0 => mkdir, 1 => move, 2 => list, 3 => observe, 4 when recover => move, _ => "Pronto, arquivo movido."
            }, null, null)),
            (r, _) => Task.FromResult(r.Op switch
            {
                "move" when ++attempts == 1 => new DesktopActionResult("Falha ao mover", Success: false),
                "list" => new DesktopActionResult("Falha ao listar", Success: false),
                _ => new DesktopActionResult("ok")
            }),
            _ => {}, default, local: true);
        Assert.DoesNotContain("Iniciando observação", result.Text);
        Assert.DoesNotContain("Pronto", result.Text);
        Assert.Contains(recover ? "Movido" : "Falha ao mover", result.Text);
        Assert.Equal(recover ? 2 : 1, attempts);
    }

    [Fact]
    public async Task RepeatedObservationsStopWithoutInventingAnOutcome()
    {
        int calls = 0;
        var result = await DesktopAgentLoop.RunAsync("Renomeie o arquivo de orçamento", AgentPrompt.Options.None,
            (_, _, _, _) => Task.FromResult(++calls <= 4
                ? new AgentPrompt.Result("```winstatusbar-desktop\n{\"steps\":[{\"action\":\"file\",\"op\":\"list\",\"path\":\".\"}],\"final\":\"Tudo pronto\"}\n```", null, null)
                : throw new Exception("loop")),
            (_, _) => Task.FromResult(new DesktopActionResult("apenas leitura")), _ => {}, default, local: true);
        Assert.DoesNotContain("Tudo pronto", result.Text);
        Assert.Contains("alteração", result.Text);
    }

    [Fact]
    public async Task EditingDisabledAndAmbiguousFoldersFailClosed()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var options = new AgentPrompt.Options([dir.FullName], false, false, null, [],
                Desktop: (_, _) => throw new Exception("unexpected operation"));
            var disabled = await AgentPrompt.RunAsync(AgentPrompt.Target.Local, Request, null, null, null, options, _ => {}, default);
            Assert.Contains("Editar", disabled.Text);
            var ambiguous = await AgentPrompt.RunAsync(AgentPrompt.Target.Local, Request, null, null, null,
                options with { AllowEdits = true, Attachments = [dir.FullName, Path.GetTempPath()] }, _ => {}, default);
            Assert.Contains("Anexe", ambiguous.Text);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ConflictsAndLockedFilesStayInPlaceAndAreReported()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string FileAt(string name) => Path.Combine(dir.FullName, name);
            Directory.CreateDirectory(FileAt("TXT"));
            File.WriteAllText(FileAt(@"TXT\a.txt"), "destino");
            File.WriteAllText(FileAt("a.txt"), "origem");
            File.WriteAllText(FileAt("b.jpg"), "ok");
            File.WriteAllText(FileAt("c.png"), "aberto");
            var result = FolderOrganization.Execute(dir.FullName, default, p => p.EndsWith("c.png"));
            Assert.False(result.Success);
            Assert.Equal(DesktopStatus.Partial, result.Status);
            Assert.Contains("a.txt", result.Text);
            Assert.Contains("c.png", result.Text);
            Assert.Equal("destino", File.ReadAllText(FileAt(@"TXT\a.txt")));
            Assert.Equal("origem", File.ReadAllText(FileAt("a.txt")));
            Assert.Equal("aberto", File.ReadAllText(FileAt("c.png")));
            Assert.Equal("ok", File.ReadAllText(FileAt(@"JPG\b.jpg")));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OrdinaryJsonRequiresCorrectionAndCannotReportAnUnexecutedPlan(bool correct)
    {
        int rounds = 0;
        var actions = new List<string>();
        var streamed = new List<string>();
        var result = await DesktopAgentLoop.RunAsync("liste as janelas", AgentPrompt.Options.None,
            (prompt, options, stream, ct) =>
            {
                if (++rounds > 2) throw new Exception("loop");
                var reply = rounds == 2 && correct
                    ? "```winstatusbar-desktop\n{\"steps\":[{\"action\":\"list_windows\"}],\"final\":\"Consultei as janelas.\"}\n```"
                    : WrongFence;
                stream(reply);
                return Task.FromResult(new AgentPrompt.Result(reply, null, null));
            },
            (r, ct) => { actions.Add(r.Action); return Task.FromResult(new DesktopActionResult("Editor")); },
            streamed.Add, default, local: true);
        Assert.Equal(2, rounds);
        Assert.DoesNotContain(streamed, t => t.Contains("inventado"));
        Assert.DoesNotContain("Pronto", result.Text);
        Assert.Equal(correct ? new[] { "context", "list_windows" } : new[] { "context" }, actions);
        Assert.Contains(correct ? "Editor" : "Nenhuma operação", result.Text);
    }
}

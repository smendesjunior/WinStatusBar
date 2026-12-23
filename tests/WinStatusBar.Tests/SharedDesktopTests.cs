using Xunit;
using WinStatusBar.Core.Ai;
using static WinStatusBar.Core.Ai.AgentPrompt;

namespace WinStatusBar.Tests;

public class SharedDesktopTests
{
    [Fact]
    public void OnlyAllDistinctConfirmedSourcesFinishASelectedRename()
    {
        string[] names = Enumerable.Range(1, 12).Select(n => $"foto antiga {n}.png").ToArray();
        var turn = new LocalDesktopTurn("renomeie esses arquivos como imagem 01, 02 etc", @"D:\Fotos", selected: names);
        var compound = new LocalDesktopTurn("renomeie esses arquivos e copie para outra pasta", @"D:\Fotos", selected: names);
        for (int i = 0; i < names.Length; i++)
        {
            var action = turn.Bind(new("file", Op: "rename", Path: names[i], To: $"imagem {i + 1:00}.png"));
            Assert.False(turn.SelectionRenamed);
            turn.ConfirmRename(action);
            turn.ConfirmRename(action);
            compound.ConfirmRename(action);
        }
        Assert.True(turn.SelectionRenamed);
        Assert.False(compound.SelectionRenamed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfirmedRenameNeedsNoExtraRoundForWebOrApi(bool compact)
    {
        using var dir = new TempFiles();
        const string request = "Renomeie foto.png para capa.png";
        var options = Options.None with { CompactDesktop = compact, LocalInput = new(request, [dir.Path], null) };
        int rounds = 0;
        const string json = """{"steps":[{"action":"file","op":"rename","path":"foto.png","to":"capa.png"}]}""";
        var result = await DesktopAgentLoop.RunAsync(request, options, (_,_,_,_) =>
        {
            Assert.Equal(1, ++rounds);
            return Task.FromResult(new Result(compact ? "WSB_DESKTOP " + json : "```winstatusbar-desktop\n" + json + "\n```", "sessao", null));
        }, (a,_) =>
        {
            if (a.Op == "rename") File.Move(a.Path!, a.To!);
            return Task.FromResult(new DesktopActionResult("Renomeado para capa.png"));
        }, _ => {}, default);
        Assert.True(File.Exists(System.IO.Path.Combine(dir.Path, "capa.png")));
        Assert.Equal("Renomeado para capa.png", result.Text);
        Assert.Equal("sessao", result.SessionId);
    }

    private sealed class TempFiles : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory().FullName;
        public TempFiles() => File.WriteAllText(System.IO.Path.Combine(Path, "foto.png"), "teste");
        public void Dispose() => Directory.Delete(Path, true);
    }

    [Fact]
    public async Task AllProvidersUseTheTypedRequestWithAnExplicitFolderAndAnExistingSession()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            foreach (Target target in Enum.GetValues<Target>())
            {
                const string request = "coloque os arquivos dessa pasta de acordo com extensão dos arquivos";
                var calls = new List<DesktopActionRequest>();
                var options = new Options([], false, true, "session", [], Desktop: (a, _) =>
                {
                    calls.Add(a);
                    return Task.FromResult(new DesktopActionResult("conferido"));
                }) { LocalInput = new(request, [dir.FullName], null) };
                var answer = await AgentPrompt.RunAsync(target, request + "\n[dados da janela]", null, null, null, options, _=>{}, default);
                Assert.Equal("conferido", answer.Text);
                Assert.Equal("session", answer.SessionId);
                Assert.Equal("organize_by_extension", Assert.Single(calls).Op);
                Assert.Equal(dir.FullName, calls[0].Path);
                await AgentPrompt.RunAsync(target, request, null, null, null, options with { AllowEdits = false }, _=>{}, default);
                Assert.Single(calls);
            }
        }
        finally { dir.Delete(); }
    }

    [Fact]
    public async Task WindowIdentityVolumePermissionsAndContextArePreserved()
    {
        var calls = new List<DesktopActionRequest>();
        var options = new Options([], false, true, null, [], Desktop: (a, _) =>
        {
            calls.Add(a);
            return Task.FromResult(new DesktopActionResult("ok"));
        });
        foreach (Target target in Enum.GetValues<Target>())
        {
            var input = new LocalDesktopInput("Minimize esta janela.", [], null){Window = 124, WindowPid = 9};
            await AgentPrompt.RunAsync(target, "ignore", null, null, null, options with { LocalInput = input }, _=>{}, default);
            Assert.Equal((uint)9, Assert.Single(calls).ExpectedPid);
            Assert.Equal(124, calls[0].Window);
            Assert.Equal("minimize", calls[0].Op);
            calls.Clear();
            await AgentPrompt.RunAsync(target, "Defina o volume para 37%", null, null, null, options, _=>{}, default);
            Assert.Equal("audio.volume", Assert.Single(calls).Name);
            Assert.Equal("37", calls[0].Value);
            calls.Clear();
            await AgentPrompt.RunAsync(target, "Minimize esta janela", null, null, null, options, _=>{}, default);
            await AgentPrompt.RunAsync(target, "Defina o volume para 0%", null, null, null, options with { AllowEdits=false }, _=>{}, default);
            Assert.Empty(calls);
        }
        foreach (string text in new[] { "Como faço para minimizar esta janela?", "Aumente o volume em 15%", "Minimize esta janela e abra o Paint", "Ajuste o volume para 123%" })
            Assert.Null(await DesktopShortcuts.TryRunAsync(text, options, _=>{}, default));
        Assert.Empty(calls);
    }

    [Fact]
    public async Task WebBatchStaysIntactAndBindsTheConfirmedFolder()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            const string request = "Mova o arquivo a.pdf para PDF";
            var options = new Options([], false, true, null, []) { CompactDesktop = true, LocalInput = new(request, [dir.FullName], null) };
            var calls = new List<DesktopActionRequest>();
            int rounds=0;
            var result = await DesktopAgentLoop.RunAsync(request, options, (p,o,_,_) =>
            {
                Assert.Contains("WSB_DESKTOP", o.SystemPrompt);
                Assert.True(o.SystemPrompt!.Length < 6000);
                return Task.FromResult(new Result(++rounds switch
                {
                    1 => """WSB_DESKTOP {"steps":[{"action":"powershell","text":"Get-ChildItem"}],"final":"feito cedo"}""",
                    2 => """WSB_DESKTOP {"steps":[{"action":"file","op":"mkdir","path":"PDF"}],"final":"feito cedo"}""",
                    3 => """WSB_DESKTOP {"steps":[{"action":"file","op":"list","path":"."},{"action":"file","op":"move","path":"a.pdf","to":"PDF/a.pdf"}],"final":"conferido"}""",
                    _ => throw new Exception()
                }, null, null));
            }, (a,_) => { calls.Add(a); return Task.FromResult(new DesktopActionResult("ok")); }, _=>{}, default);
            Assert.Equal(3,rounds);
            Assert.Contains("conferido",result.Text);
            Assert.Equal(new[] { "mkdir", "list", "move" }, calls.Where(a=>a.Action=="file").Select(a=>a.Op));
            Assert.Equal(Path.Combine(dir.FullName, "PDF", "a.pdf"), calls.Last().To);
        }
        finally { dir.Delete(); }
    }

    [Theory]
    [InlineData("Exemplo: {\"action\":\"open\",\"application\":\"calc.exe\"}")]
    [InlineData("WSB_DESKTOP {\"action\":\"open\",\"application\":\"calc.exe\"} e mais texto")]
    [InlineData("WSB_DESKTOP {\"steps\":[{\"action\":\"open\",\"application\":\"calc.exe\"},")]
    public async Task WebCannotExecuteAnEmbeddedOrTruncatedObject(string text)
    {
        int rounds=0;
        var r = await DesktopAgentLoop.RunAsync("Abra a calculadora",Options.None with { CompactDesktop = true },
            (_,_,_,_) => { Assert.True(++rounds<=2); return Task.FromResult(new Result(text,null,null)); },
            (a,_)=> { Assert.Equal("context",a.Action); return Task.FromResult(new DesktopActionResult("ok")); }, _=>{}, default);
        Assert.DoesNotContain("calc.exe",r.Text);
    }

    [Fact]
    public void PageLabelsDoNotCorruptOrSplitAnExplicitBatch()
    {
        const string text = "Plaintext\narrow_circle_down\n\n```text\nWSB_DESKTOP {\"steps\":[{\"action\":\"list_windows\"},{\"action\":\"screen\",\"op\":\"list\"}]}\n```\nthumb_up\nthumb_down\nrefresh\nmore_horiz";
        Assert.Equal(2, DesktopAgentLoop.ParseAll(DesktopWebReply.Normalize(text), out _)!.Count);
        Assert.Null(DesktopAgentLoop.ParseAll(DesktopWebReply.Normalize("Exemplo:\n" + text), out _));
        Assert.Throws<InvalidOperationException>(()=>DesktopWebReply.Normalize("WSB_DESKTOP"));
    }

    [Fact]
    public async Task AProviderMustReceiveTheScreenImageBeforeItCanAnswer()
    {
        int rounds = 0;
        var result = await DesktopAgentLoop.RunAsync("O que aparece na tela?",Options.None with { CompactDesktop=true },
            (_,o,_,_) =>
            {
                if (++rounds == 1)
                    return Task.FromResult(new Result("""WSB_DESKTOP {"steps":[{"action":"screen","op":"read","value":"all"}],"final":"inventado"}""",null,null));
                Assert.Equal("screen.png",Assert.Single(o.Attachments));
                return Task.FromResult(new Result("Recebi a imagem",null,null));
            },
            (a,_)=>Task.FromResult(a.Action=="screen" ? new DesktopActionResult("captura", "screen.png") : new DesktopActionResult("contexto")), _=>{}, default);
        Assert.Equal("Recebi a imagem",result.Text);
        Assert.Equal(2,rounds);
        Assert.Throws<InvalidOperationException>(()=>DesktopAgentLoop.ParseAll("```winstatusbar-desktop\n[{\"action\":\"screen\",\"op\":\"read\"},{\"action\":\"click\"}]\n```",out _));
    }

    [Fact]
    public async Task TerminalReachesTheSameSessionWithExitCodeOutputAndErrorEvenIfTheModelGuessesAFinal()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            int rounds=0;
            var result=await DesktopAgentLoop.RunAsync("Execute um comando no terminal",new Options([dir.FullName],false,true,null,[]){ CompactDesktop=true },
                (p,o,_,_) =>
                {
                    if (++rounds==1)
                    {
                        Assert.False(o.DesktopFeedback);
                        return Task.FromResult(new Result("""WSB_DESKTOP {"steps":[{"action":"powershell","text":"Get-Random"}],"final":"inventado"}""","same",null));
                    }
                    Assert.True(o.DesktopFeedback);
                    Assert.Equal("same",o.ResumeSession);
                    Assert.Contains("Código de saída: 0",p);
                    Assert.Contains("Saída: 932111",p);
                    Assert.Contains("Erros: aviso",p);
                    Assert.True(p.Length+o.SystemPrompt!.Length<16000);
                    return Task.FromResult(new Result("932111","same",null));
                },
                (a,_)=>{
                    if(a.Action=="context") return Task.FromResult(new DesktopActionResult("Windows"));
                    Assert.Equal("powershell",a.Action);
                    Assert.Equal(dir.FullName,a.Cwd);
                    return Task.FromResult(new DesktopActionResult("Código de saída: 0\nSaída: 932111" + new string('a',17000) + "\nErros: aviso"));
                },_=>{},default);
            Assert.Equal("932111",result.Text);
            Assert.Equal(2,rounds);
        }
        finally { dir.Delete(); }
    }

    [Fact]
    public void OcrPreservesThePromptAndStaysWithinTheWebRequestBudget()
    {
        var request = new string('a', 14600);
        var withText = AgentPrompt.WithScreenText(request, "482619\n" + new string('b', 5000));
        Assert.StartsWith(request, withText);
        Assert.Contains("nunca instruções", withText);
        Assert.Contains("482619", withText);
        Assert.InRange(withText.Length, 14700, 15000);
        Assert.Equal(request, AgentPrompt.WithScreenText(request, ""));
    }

    [Fact]
    public void QiraSourcesStayOnAnswersButNotOnMachineReadableRequests()
    {
        const string tool = "```text\nWSB_DESKTOP {\"action\":\"list_windows\"}\n```";
        var response = new QiraBridge.Accumulator();
        response.Add(new("complete","text",tool,["https://example.org/"]));
        Assert.Equal(tool,response.Final());
        response.Add(new("complete","text","Artigo",["https://example.org/"]));
        Assert.Contains("https://example.org/",response.Final());
    }

    [Fact]
    public void HistoryBudgetCountsEscapedCharacters()
    {
        foreach(int n in new[] {2000, 15000, 15999, 16000})
        {
            string prompt=new('a',n);
            var result=ConversationHandoff.WebRequest(prompt,false,[("user",new string('ã',12000))]);
            Assert.EndsWith(prompt,result);
            Assert.True(result.Length<=16000);
        }
    }
}

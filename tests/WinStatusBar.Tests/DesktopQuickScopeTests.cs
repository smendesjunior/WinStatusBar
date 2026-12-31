using WinStatusBar.Core.Ai;
using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class DesktopQuickScopeTests
{
    private const string Secret = "WORD-CONFIDENCIAL";
    private static readonly QuickTarget Window = new(313, 12, "winword", Secret, [@"C:\docs\a.pdf"], Secret);
    private static readonly QuickAction Pdf = new("pdf.word", "Converter", "PDF", Agent: "Converta o PDF");

    [Fact]
    public async Task FilesOnlyNeverFetchesDesktopContextOrSendsWindowData()
    {
        var input = new LocalDesktopInput(Pdf.Agent!, Window.Files, null) { QuickScope = new(Pdf, Window) };
        var options = AgentPrompt.Options.None with { AllowEdits = true, LocalInput = input, Attachments = input.Attachments };
        int rounds = 0;
        var executed = new List<DesktopActionRequest>();
        var result = await DesktopAgentLoop.RunAsync(ActionCatalog.AgentRequest(Pdf, Window, ""), options,
            (prompt, request, _, _) =>
            {
                Assert.DoesNotContain(Secret, prompt + request.SystemPrompt);
                Assert.DoesNotContain(DesktopAgentLoop.ContextMarker, request.SystemPrompt);
                Assert.DoesNotContain(request.History, item => item.Content.Contains(Secret));
                Assert.False(request.AllowEdits);
                return Task.FromResult(new AgentPrompt.Result(++rounds == 1
                    ? "```winstatusbar-desktop\n{\"action\":\"file\",\"op\":\"info\",\"path\":\"C:/docs/a.pdf\"}\n```"
                    : "Consultei o PDF.", null, null));
            },
            (a, _) =>
            {
                executed.Add(a);
                return Task.FromResult(new DesktopActionResult(a.Action == "file" ? "A.pdf" : Secret));
            }, _ => { }, default);
        Assert.Equal("file", Assert.Single(executed).Action);
        Assert.DoesNotContain(Secret, result.Text);
    }

    [Fact]
    public async Task RefusesTheEntirePlanBeforeDispatchWhenTheSecondStepLeavesTheSelection()
    {
        var options = AgentPrompt.Options.None with
        {
            LocalInput = new(Pdf.Agent!, Window.Files, null) { QuickScope = new(Pdf, Window) }
        };
        int effects = 0;
        await DesktopAgentLoop.RunAsync("Converta o PDF", options,
            (_, _, _, _) => Task.FromResult(new AgentPrompt.Result(
                "```winstatusbar-desktop\n{\"steps\":[{\"action\":\"file\",\"op\":\"info\",\"path\":\"C:/docs/a.pdf\"},{\"action\":\"open\",\"path\":\"C:/outro/b.pdf\"}]}\n```", null, null)),
            (_, _) => { effects++; return Task.FromResult(new DesktopActionResult("executou")); }, _ => { }, default);
        Assert.Equal(0, effects);
    }

    [Fact]
    public void RestrictsFilesAndNewOutputsWithoutOverwriting()
    {
        var scope = new DesktopQuickScope(Pdf, Window);
        Assert.Equal(@"C:\docs\a.pdf", scope.Bind(new("file", Op: "read", Path: @"C:\docs\a.pdf")).Path);
        Assert.Equal(@"C:\docs\saida.txt", scope.Bind(new("file", Op: "write", Path: "saida.txt", Text: "resultado")).Path);
        DesktopActionRequest[] invalid =
        [
            new("file", Op: "write", Path: @"C:\docs\a.pdf"),
            new("file", Op: "copy", Path: @"C:\docs\a.pdf", To: @"C:\outro\resultado.pdf"),
            new("file", Op: "read", Path: @"C:\docs\b.pdf"),
            new("file", Op: "write", Path: @"C:\docs\saida.txt", Overwrite: true),
            new("file", Op: "write", Path: @"C:\docs\a.pdf:fluxo"),
            new("file", Op: "write", Path: @"\\servidor\remoto\x.txt"),
            new("file", Op: "write", Path: @"..\saida.txt"),
            new("file", Op: "write", Path: @"C:\docs\saida.cmd"),
            new("context"), new("observe_foreground"), new("clipboard_get"), new("screen", Op: "read"),
            new("powershell", Text: "…"), new("request_elevation"), new("office", Op: "save")
        ];
        foreach (var action in invalid) Assert.Throws<InvalidOperationException>(() => scope.Bind(action));
    }

    [Fact]
    public async Task BoundWindowRejectsOtherWindowsAndSendOrPublish()
    {
        var scope = new DesktopQuickScope(new("mail.correct", "Corrigir", "Mensagens", Agent: "Melhore"), Window);
        var fill = scope.Bind(new("uia", Name: "Rascunho", ControlAction: "fill", Text: "Olá"));
        Assert.Equal(Window.Window.ToInt64(), fill.Window);
        Assert.Equal(Window.Pid, fill.ExpectedPid);
        Assert.Throws<InvalidOperationException>(() => scope.Bind(fill with { Window = 77 }));
        Assert.Throws<InvalidOperationException>(() => scope.Bind(fill with { Target = "Outra janela" }));
        Assert.Throws<InvalidOperationException>(() => scope.Bind(new("uia", Name: "Enviar", ControlAction: "click")));
        Assert.Throws<InvalidOperationException>(() => scope.Bind(new("keys", Keys: "Enter")));
        Assert.Throws<InvalidOperationException>(() => scope.Bind(new("file", Op: "read", Path: Window.Files[0])));
        var options = AgentPrompt.Options.None with { LocalInput = new("Ajuste o volume para 7%", [], null) { QuickScope = scope } };
        Assert.Null(await DesktopShortcuts.TryRunAsync("", options, _ => { }, default));
    }
}

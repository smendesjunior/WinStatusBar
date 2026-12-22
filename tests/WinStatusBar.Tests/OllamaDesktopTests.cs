using System.Text.Json.Nodes;
using WinStatusBar.Core.Ai;
using Xunit;

namespace WinStatusBar.Tests;

public class OllamaDesktopTests
{
    [Fact]
    public void AttachedContextKeepsTheTypedRequestLast()
    {
        const string text = "Recolha a janela para a barra de tarefas.";
        string withContext = OllamaDesktopTools.WithContext(text + "\n\n[Captura]\nDados da janela", text);
        Assert.EndsWith(text, withContext);
        Assert.StartsWith("[Captura]", withContext);
        Assert.Equal(text, OllamaDesktopTools.WithContext(text, text));
    }

    [Theory]
    [InlineData("snap_left")]
    [InlineData("snap_right")]
    public void ATaskbarRequestCannotSnapToTheSide(string op)
    {
        const string request = "Recolha essa janela para a barra de tarefas.";
        var turn = new LocalDesktopTurn(request, null);
        var snap = new DesktopActionRequest("window", Op: op);
        Assert.Contains("minimize", Assert.Throws<InvalidOperationException>(() => turn.Bind(snap)).Message);
        Assert.Equal("minimize", turn.Bind(new("window", Op: "minimize")).Op);
        Assert.Equal(snap, new LocalDesktopTurn("Encaixe na lateral", null).Bind(snap));
    }

    [Fact]
    public async Task NativeCallsUseCapturedWindowAndReturnEvidenceBeforeAnswering()
    {
        var tools = new OllamaDesktopTools();
        var input = new LocalDesktopInput("Deixe esta janela bem grande", [], null) { Window = 321, WindowPid = 77 };
        var options = AgentPrompt.Options.None with { LocalInput = input, NativeTools = tools };
        var actions = new List<DesktopActionRequest>();
        int rounds = 0;
        var result = await DesktopAgentLoop.RunAsync(input.Text, options, (prompt, o, _, _) =>
        {
            var messages = tools.Begin(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }));
            if (++rounds == 1)
            {
                Assert.DoesNotContain("winstatusbar-desktop", o.SystemPrompt);
                tools.Read(JsonNode.Parse("""{"message":{"tool_calls":[{"function":{"name":"window","arguments":{"op":"maximize"}}}]}}""")!);
                tools.Read(JsonNode.Parse("""{"done":true}""")!);
                return Task.FromResult(new AgentPrompt.Result("", null, null));
            }
            Assert.Equal(2, rounds);
            var feedback = messages.Single(m => (string?)m?["role"] == "tool");
            Assert.Equal("window", (string?)feedback?["tool_name"]);
            Assert.Contains("estado confirmado", (string?)feedback?["content"]);
            Assert.NotNull(messages[1]?["tool_calls"]);
            return Task.FromResult(new AgentPrompt.Result("Maximizei a janela.", null, null));
        }, (r, _) => { actions.Add(r); return Task.FromResult(new DesktopActionResult("estado confirmado")); },
            _ => {}, default, local: true);
        Assert.Equal("Maximizei a janela.", result.Text);
        var action = Assert.Single(actions, a => a.Action == "window");
        Assert.Equal(321, action.Window);
        Assert.Equal((uint)77, action.ExpectedPid);
        Assert.Equal(321, actions.First().Window);
    }

    [Theory]
    [InlineData("file", """{"op":"move","path":".","to":"Nova","filter":"*.pdf"}""")]
    [InlineData("file", """{"op":"organize_by_extension","path":"."}""")]
    [InlineData("window", """{"op":"minimize","action":"open"}""")]
    [InlineData("window", "{}")]
    [InlineData("unknown", "{}")]
    public void InvalidToolCallsCannotDispatch(string name, string args)
    {
        var tools = new OllamaDesktopTools();
        tools.Begin([]);
        tools.Read(JsonNode.Parse($$$"""{"message":{"tool_calls":[{"function":{"name":"{{{name}}}","arguments":{{{args}}} }}]},"done":true}""")!);
        Assert.Throws<InvalidOperationException>(() => tools.Steps());
    }

    [Fact]
    public void IncompleteResponseCannotStartAnyOperation()
    {
        var tools = new OllamaDesktopTools();
        tools.Begin([]);
        tools.Read(JsonNode.Parse("""{"message":{"tool_calls":[{"function":{"name":"window","arguments":{"op":"close"}}}]}}""")!);
        Assert.Throws<InvalidOperationException>(() => tools.Steps());
    }

    [Fact]
    public async Task ExplicitSingleFolderEndsBeforeAnUnrequestedSecondMutation()
    {
        var tools = new OllamaDesktopTools();
        var options = AgentPrompt.Options.None with { NativeTools = tools };
        int calls = 0;
        var answer = await DesktopAgentLoop.RunAsync("Crie uma pasta Fotos aqui.", options, (_, _, _, _) =>
        {
            Assert.Equal(1, ++calls);
            tools.Begin([]);
            tools.Read(JsonNode.Parse("""{"message":{"tool_calls":[{"function":{"name":"file","arguments":{"op":"mkdir","path":"Fotos"}}}]},"done":true}""")!);
            return Task.FromResult(new AgentPrompt.Result("", null, null));
        }, (r, _) => Task.FromResult(new DesktopActionResult("Pasta pronta: Fotos")), _ => {}, default, local: true);
        Assert.Contains("Pasta pronta", answer.Text);
        Assert.False(new LocalDesktopTurn("Crie a pasta Fotos e mova o PDF para lá", null)
            .CompletesRequest(new("file", Op: "mkdir", Path: "Fotos")));
    }

    [Fact]
    public async Task ASecondIdenticalNativeOpenDoesNotLaunchTwice()
    {
        int opened = 0;
        var tools = new OllamaDesktopTools();
        var answer = await DesktopAgentLoop.RunAsync("Abra a calculadora", AgentPrompt.Options.None with { NativeTools = tools },
            (_, _, _, _) =>
            {
                tools.Begin([]);
                tools.Read(JsonNode.Parse("""{"message":{"tool_calls":[{"function":{"name":"open","arguments":{"application":"calc.exe"}}}]},"done":true}""")!);
                return Task.FromResult(new AgentPrompt.Result("", null, null));
            }, (r, _) =>
            {
                if (r.Action == "open") opened++;
                return Task.FromResult(new DesktopActionResult("Calculadora aberta."));
            }, _ => {}, default, local: true);
        Assert.Equal(1, opened);
        Assert.Contains("Calculadora aberta", answer.Text);
    }

    [Fact]
    public async Task EmptyResponseAfterVerifiedStepsStillReportsTheResult()
    {
        var tools = new OllamaDesktopTools();
        int calls = 0;
        var answer = await DesktopAgentLoop.RunAsync("Resolva isso", AgentPrompt.Options.None with { NativeTools = tools },
            (_, _, _, _) =>
            {
                tools.Begin([]);
                if (++calls > 1) return Task.FromResult(new AgentPrompt.Result("", null, "Sem resposta"));
                tools.Read(JsonNode.Parse("""{"message":{"tool_calls":[{"function":{"name":"file","arguments":{"op":"mkdir","path":"Fotos"}}}]},"done":true}""")!);
                return Task.FromResult(new AgentPrompt.Result("", null, null));
            }, (r, _) => Task.FromResult(new DesktopActionResult("Pasta pronta: Fotos")), _ => {}, default, local: true);
        Assert.Contains("Pasta pronta", answer.Text);
        Assert.Null(answer.Error);
    }

    [Fact]
    public void FileReferencesUseTheActualSelection()
    {
        var turn = new LocalDesktopTurn("Duplique esse arquivo que marquei", @"D:\teste", selected: ["orçamento B.pdf"]);
        Assert.Throws<InvalidOperationException>(() => turn.Bind(new("file", Op: "copy", Path: "orçamento A.pdf", To: "cópia.pdf")));
        Assert.Equal(@"D:\teste\orçamento B.pdf", turn.Bind(new("file", Op: "copy", Path: "orçamento B.pdf", To: "cópia.pdf")).Path);
    }

    [Fact]
    public void TargetOfNextStepChangesAfterOpeningAnApp()
    {
        var turn = new LocalDesktopTurn("abra outra janela e maximize", null, 321, 77);
        turn.RememberWindow("Janela de origem: teste — Editor de teste [321]\nOutras janelas: Excel");
        Assert.Equal(321, turn.BindWindow(new("window", Op: "maximize")).Window);
        Assert.Equal(321, turn.BindWindow(new("window", Op: "maximize", Target: "teste — Editor de teste [321]")).Window);
        Assert.Equal(321, turn.BindWindow(new("window", Op: "maximize", Target: "321")).Window);
        Assert.Equal(321, turn.BindWindow(new("window", Op: "maximize", Target: "Editor de teste")).Window);
        Assert.Equal(0, turn.BindWindow(new("window", Op: "maximize", Target: "Excel")).Window);
        turn.Executed(new("open", Application: "notepad.exe"));
        Assert.Equal(0, turn.BindWindow(new("window", Op: "maximize")).Window);
    }

    [Theory]
    [InlineData("Como faço para fechar essa janela?")]
    [InlineData("Me dê um script para abrir o navegador")]
    [InlineData("Me dê um exemplo de código para abrir o navegador")]
    [InlineData("Explique como mudar o volume sem fazer alterações")]
    public void InstructionsOnlyStayText(string input) => Assert.True(LocalDesktopTurn.TextOnly(input));
}

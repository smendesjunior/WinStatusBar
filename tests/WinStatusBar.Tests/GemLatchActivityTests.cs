using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Gemini;
using Xunit;

namespace WinStatusBar.Tests;

/// <summary>
/// Pedido de 17/12/2026: a tarefa que o GemLatch Switch entrega ao Gemini aparece na linha do Gemini, e a do Antigravity
/// continua na linha dele. A cota do Gemini passa a seguir a mesma cadência do Codex e do Antigravity.
/// </summary>
public class GemLatchActivityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 11, 0, 30, TimeSpan.FromHours(-3));

    private static string State(string state, bool active, string step = "batch_read", string route = "web-auto",
        string project = @"C:\Projetos\Exemplo", int secondsAgo = 5, string deadline = "2026-12-17T11:10:00-03:00") =>
        $$"""
        {"versao":1,"pid":4321,"id":"abc","ativo":{{(active ? "true" : "false")}},"estado":"{{state}}","rota":"{{route}}",
         "origem":"antigravity","projeto":{{System.Text.Json.JsonSerializer.Serialize(project)}},"modelo":"","passo":"{{step}}",
         "inicio":"2026-12-17T11:00:00-03:00","atualizado":"{{Now.AddSeconds(-secondsAgo):o}}","prazo":"{{deadline}}"}
        """;

    [Fact]
    public void RunningTaskBelongsToGeminiAndSaysWhatItIsDoing()
    {
        var session = GemLatchActivity.Parse(State("executando", true), Now, _ => true)!;
        Assert.Equal("ai:gemini", session.AgentKey);
        Assert.Equal("Gemini", session.DisplayAgent);
        Assert.Equal(AgentState.Running, session.State);
        Assert.True(session.IsWorking);
        Assert.True(session.Delegated);
        Assert.Equal("Análise de Exemplo", session.Title);
        Assert.Equal("Lendo arquivos · GemLatch", session.Caption);
        Assert.Equal(@"C:\Projetos\Exemplo", session.ProjectDir);
        Assert.Equal(Now.AddSeconds(-5), session.LastActivity);
        Assert.False(session.ExecutionEnded);
        Assert.Contains("Antigravity", session.ObservationSource);
    }

    [Theory]
    [InlineData("aguardando_permissao", AgentState.WaitingApproval)]
    [InlineData("aguardando_voce", AgentState.WaitingInput)]
    public void WaitingForThePersonIsShownAsWaiting(string state, AgentState expected)
    {
        var session = GemLatchActivity.Parse(State(state, true), Now, _ => true)!;
        Assert.Equal(expected, session.State);
        Assert.Contains("GemLatch", session.Caption);
    }

    [Theory]
    [InlineData("concluido", AgentState.Completed)]
    [InlineData("erro", AgentState.Error)]
    [InlineData("interrompido", AgentState.Interrupted)]
    public void FinishedTaskStaysAsTheLastOneForTwelveHours(string state, AgentState expected)
    {
        var session = GemLatchActivity.Parse(State(state, false), Now, _ => false)!; // o GemLatch pode já ter fechado
        Assert.Equal(expected, session.State);
        Assert.True(session.ExecutionEnded);
        Assert.Null(GemLatchActivity.Parse(State(state, false, secondsAgo: 13 * 3600), Now, _ => true));
    }

    [Fact]
    public void TaskLeftActiveByAClosedGemLatchIsNotShownAsRunning()
    {
        var closed = GemLatchActivity.Parse(State("executando", true), Now, _ => false)!;
        Assert.Equal(AgentState.Interrupted, closed.State);
        Assert.True(closed.ExecutionEnded);
        var overdue = GemLatchActivity.Parse(State("executando", true, deadline: "2026-12-17T10:58:00-03:00"), Now, _ => true)!;
        Assert.Equal(AgentState.Interrupted, overdue.State);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{"ativo":true,"estado":"executando"}""")]
    [InlineData("""{"id":"abc","ativo":true,"atualizado":"ontem"}""")]
    [InlineData("""{"id":"abc","ativo":true,"pid":"x","atualizado":12}""")]
    public void UnreadableStateShowsNothing(string json) => Assert.Null(GemLatchActivity.Parse(json, Now, _ => true));

    [Fact]
    public void TransientStateCannotEndWorkAndCompletedEventFiresOnce()
    {
        var provider = new GemLatchActivity();
        int events = 0;
        provider.TaskEnded += () => events++;
        void Observe(string? json) => provider.Observe(json, Now, (_, _) => true);
        Observe(State("executando", true));
        Observe("{");
        Observe(null);
        Assert.True(Assert.Single(provider.Sessions).ObservationStale);
        Observe(State("executando", true));
        Assert.True(Assert.Single(provider.Sessions).IsWorking);
        Assert.Equal(0, events);
        Observe(State("concluido", false));
        Observe(State("concluido", false));
        Assert.Equal(1, events);
    }

    [Fact]
    public void UnrecognizedOrInconsistentStateCannotProveDelivery()
    {
        foreach (string json in new[]
        {
            State("executando", false), State("concluido", true), State("novo", false),
            State("executando", true, secondsAgo: -3600),
            State("executando", true, secondsAgo: 7200).Replace("\"pid\":4321,", "").Replace("\"prazo\"", "\"outro\""),
            State("executando", true).Replace("\"versao\":1", "\"versao\":2")
        }) Assert.Null(GemLatchActivity.Parse(json, Now, _ => true));
        Assert.False(GemLatchActivity.SameProcess("GemLatch Switch", Now, Now.AddMinutes(-2)));
        Assert.True(GemLatchActivity.SameProcess("GemLatch Switch", Now.AddHours(-1), Now.AddMinutes(-2)));
    }

    [Fact]
    public void StepsAreDescribedInPlainWords()
    {
        Assert.Equal("Enviando o pedido ao Gemini", GemLatchActivity.StepText("", "web-auto"));
        Assert.Equal("Enviando o pedido pela API", GemLatchActivity.StepText("", "api"));
        Assert.Equal("Tarefa recebida", GemLatchActivity.StepText("get_pending_task", "web-auto"));
        Assert.Equal("Pesquisando no código", GemLatchActivity.StepText("code_search", "web-auto"));
        Assert.Equal("Uma leitura falhou; tentando de novo", GemLatchActivity.StepText("batch_read (falha: timeout)", "web-auto"));
        Assert.Equal("Lendo 3 arquivos…", GemLatchActivity.StepText("Lendo 3 arquivos…", "api")); // rota pela API: texto pronto
        Assert.Null(GemLatchActivity.Parse(State("executando", true, project: ""), Now, _ => true)!.ProjectDir);
    }

    [Fact]
    public void GeminiDoingTheDelegatedWorkWinsTheTieWhileAntigravityKeepsItsOwnTask()
    {
        var gemini = GemLatchActivity.Parse(State("executando", true, secondsAgo: 40), Now, _ => true)!;
        var antigravity = new AgentSession { Kind = AgentKind.Api, ProviderId = "antigravity", Id = "antigravity-desktop:1",
            State = AgentState.Running, LastActivity = Now };
        string? front = TaskActivityService.ForegroundKey("Antigravity");
        AgentSession[] both = [antigravity, gemini];
        // Mesmo com o Antigravity em primeiro plano e mais recente, quem trabalha agora é o Gemini.
        Assert.Same(gemini, TaskActivityService.ChooseByKey(both, "auto", front));
        // Cada linha do menu continua com a tarefa do próprio agente.
        Assert.Same(antigravity, TaskActivityService.ChooseByKey(both, "ai:antigravity", front));
        Assert.Same(gemini, TaskActivityService.ChooseByKey(both, "ai:gemini", front));
        // Terminada a delegação, o Antigravity volta a ser o agente trabalhando.
        var done = GemLatchActivity.Parse(State("concluido", false), Now, _ => true)!;
        Assert.Same(antigravity, TaskActivityService.ChooseByKey([antigravity, done], "auto", front));
        // Um pedido de permissão em qualquer agente continua na frente.
        var codex = new AgentSession { Kind = AgentKind.Codex, Id = "code", State = AgentState.WaitingApproval, LastActivity = Now.AddMinutes(-9) };
        Assert.Same(codex, TaskActivityService.ChooseByKey([antigravity, gemini, codex], "auto", front));
    }

    [Fact]
    public void BarReadsGemLatchTasksAndRefreshesGeminiQuotaLikeTheOtherAis()
    {
        string hub = RepoSource.Read("src", "WinStatusBar", "Services", "MonitoringHub.cs");
        Assert.Contains("Activity.Add(GemLatchTasks);", hub);
        Assert.Contains("GemLatchTasks.Poll();", hub);
        Assert.Contains("!s.DisabledApiActivityProviders.Contains(\"gemini\")", hub);
        Assert.Contains("GemLatchTasks.TaskEnded +=", hub);
        // Mesma cadência do Codex e do Antigravity; Copilot segue no mínimo de 5 min.
        Assert.Contains("GoogleUsageSession.SetInterval(Codex.QuotaInterval);", hub);
        Assert.Contains("MicrosoftCreditsSession.SetInterval(AppSettings.WebQuotaInterval(", hub);
        string quota = RepoSource.Read("src", "WinStatusBar", "Services", "GoogleUsageSession.cs");
        Assert.DoesNotContain("_timer.Interval = TimeSpan.FromMinutes(5);", quota); // o intervalo escolhido vale desde a abertura
        Assert.Contains("Current.Updated > _interval : profile", quota);
    }
}

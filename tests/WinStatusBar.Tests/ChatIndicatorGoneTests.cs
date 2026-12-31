using WinStatusBar.Core.Ai;
using WinStatusBar.Services;
using Xunit;

namespace WinStatusBar.Tests;

public class ChatIndicatorGoneTests
{
    private static readonly string?[] CodexTitles = ["Responder saudação", CodexQuotaStopsTests.Title, null, ""];

    [Fact]
    public void GluedTitleIsTheTrackedConversation() =>
        Assert.True(ChatProbeSchedule.MatchesThread(CodexQuotaStopsTests.GluedTitle, CodexTitles));

    [Theory]
    [InlineData("analisar processo de fulano de tal", true)]
    [InlineData("  Responder saudação  ", true)]
    [InlineData(CodexQuotaStopsTests.Title + "2", false)]
    [InlineData("Analisar cota por IA", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void MatchesOnlyTheSameTitleOrTheTitleFollowedByASpace(string? window, bool expected) =>
        Assert.Equal(expected, ChatProbeSchedule.MatchesThread(window, CodexTitles));

    private static DateTimeOffset Now => DateTimeOffset.UtcNow;

    [Theory]
    [InlineData(ChatActivityProvider.App.ChatGpt)]
    [InlineData(ChatActivityProvider.App.Claude)]
    [InlineData(ChatActivityProvider.App.Qira)]
    public void SameAndPrefixTitlesHaveDistinctIdentities(ChatActivityProvider.App app)
    {
        using var provider = new ChatActivityProvider(app, () => true, () => ["Projeto"]);
        var now = Now;
        provider.Apply([new("one", "Projeto", "busy"), new("two", "Projeto", "busy"), new("three", "Projeto executivo", "busy")], now, default);
        Assert.Equal(3, provider.Sessions.Select(s => s.Id).Distinct().Count());
        provider.Apply([new("one", "Renomeado", "busy")], now.AddSeconds(3), default);
        var running = Assert.Single(provider.Sessions, s => s.State == AgentState.Running);
        Assert.Equal(now, running.StartedAt);
        Assert.Equal("Renomeado", running.Title);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingIndicatorCannotProveRejectionOrCompletion(bool knownTitle)
    {
        using var provider = new ChatActivityProvider(ChatActivityProvider.App.ChatGpt, () => true)
        {
            CodexBlockedReason = () => "créditos esgotados",
            CodexThreadTitles = () => knownTitle ? ["Projeto"] : []
        };
        provider.Apply([new("one", "Projeto", "busy")], Now, default);
        provider.Apply([], Now, default);
        var lost = Assert.Single(provider.Sessions);
        Assert.Equal(AgentState.Unknown, lost.State);
        Assert.True(lost.ObservationStale);
        Assert.False(lost.ExecutionEnded);
    }

    [Fact]
    public void RepeatedProbeFailuresStayUnknownUntilPositiveObservation()
    {
        using var provider = new ChatActivityProvider(ChatActivityProvider.App.Claude, () => true);
        var now = Now;
        provider.Apply([new("one", "Projeto", "busy")], now, default);
        for (int i = 1; i <= 10; i++)
        {
            provider.CheckFreshness(now.AddSeconds(i), default, failed: true);
            var old = Assert.Single(provider.Sessions);
            Assert.True(old.ObservationStale);
            Assert.False(old.IsWorking);
            Assert.False(old.ExecutionEnded);
        }
        provider.Apply([new("one", "Projeto", "live")], now.AddSeconds(15), default);
        Assert.True(Assert.Single(provider.Sessions).IsWorking);
    }

    [Fact]
    public void StalledOrLateProbeCannotKeepTaskFresh()
    {
        bool enabled = true;
        var now = Now;
        using var provider = new ChatActivityProvider(ChatActivityProvider.App.ChatGpt, () => enabled);
        provider.Apply([new("one", "Projeto", "busy")], now, default);
        provider.Apply([new("one", "Projeto", "busy")], now.AddSeconds(5), default);
        provider.CheckFreshness(now.AddSeconds(22), default);
        Assert.True(Assert.Single(provider.Sessions).IsWorking);
        provider.CheckFreshness(now.AddSeconds(35), default);
        Assert.True(Assert.Single(provider.Sessions).ObservationStale);
        provider.Apply([new("late", "Cancelado", "busy")], Now, new CancellationToken(true));
        Assert.Single(provider.Sessions);
        enabled = false;
        provider.Apply([new("late", "Desativado", "busy")], Now, default);
        Assert.Empty(provider.Sessions);
    }
}

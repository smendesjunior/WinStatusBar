using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Settings;
using Xunit;
using T = WinStatusBar.Core.Ai.AgentPrompt.Target;

namespace WinStatusBar.Tests;

public class ClipNameAgentTests
{
    private static AgentPrompt.Catalog Catalog(params string[] ids)
        => new(ids.Select(id => new AgentPrompt.ModelOption(id, id, ["high", "low", "minimal", "none"], "high")).ToArray(),
            null, null, null);

    [Theory]
    [InlineData(T.Claude, "claude-haiku-5-5")]
    [InlineData(T.Api, "gpt-5.4-nano")]
    [InlineData(T.Api, "gemini-3.1-flash-lite")]
    public void SameLightRouterAndLowestEffort(T target, string expected)
    {
        var catalog = Catalog("gemini-2.5-pro", "claude-opus", "gpt-5-mini", expected);
        var choice = ClipNameAgent.Select(target, catalog);
        Assert.Equal(expected, choice?.Model);
        Assert.Equal("none", choice?.Effort);
        Assert.Equal(AutoDestinationRouter.Routers(new Dictionary<T, AgentPrompt.Catalog> { [target] = catalog }).Single(), choice);
    }

    [Theory]
    [InlineData(T.Api, "gemini-3-pro")]
    [InlineData(T.Api, "gpt-4o-mini-tts")]
    [InlineData(T.Api, "gemini-2.5-flash-image")]
    [InlineData(T.Api, "gpt-5-mini-search")]
    [InlineData(T.Claude, "claude-opus")]
    [InlineData(T.Claude, "gpt-5-mini")]
    [InlineData(T.Codex, "gpt-5-mini")]
    [InlineData(T.Local, "phi4-mini")]
    [InlineData(T.Gemini, "gemini-flash")]
    public void NoFallbackToHeavyModelsMediaOrAgents(T target, string id)
        => Assert.Null(ClipNameAgent.Select(target, Catalog(id)));

    [Fact]
    public void NoHighEffortOrUnavailableCatalog()
    {
        Assert.Null(ClipNameAgent.Select(T.Api, new([new("gpt-mini", "mini", ["high"], "high")], null, null, null)));
        Assert.Null(ClipNameAgent.Select(T.Api, Catalog("gpt-mini") with { Error = "sem acesso" }));
        Assert.NotNull(ClipNameAgent.Select(T.Claude, new([new("haiku", "Haiku", [], null)], null, null, null)));
    }

    [Fact]
    public void ClipboardDataOnlyInStdinAndNoToolsOrSession()
    {
        const string sample = "dado de teste @Teste & %PATH%";
        var options = ClipNameAgent.Options;
        Assert.True(options.Ephemeral);
        Assert.False(options.AllowEdits || options.FullAccess || options.Web);
        Assert.Empty(options.Attachments);
        Assert.Empty(options.History);
        Assert.Empty(options.AllowedTools);
        Assert.Null(options.Desktop);
        Assert.Null(options.ResumeSession);
        var (args, stdin) = AgentPrompt.ClaudeArguments(sample, "haiku", "low", options, [], false);
        Assert.Equal(sample, stdin);
        Assert.DoesNotContain(args, a => a.Contains(sample));
        Assert.Equal("", args[args.IndexOf("--tools") + 1]);
        Assert.Equal("1", args[args.IndexOf("--max-turns") + 1]);
        Assert.Equal(options.SystemPrompt, args[args.IndexOf("--system-prompt") + 1]);
        foreach (string flag in new[] { "--safe-mode", "--restricted", "--disable-slash-commands",
                     "--no-session-persistence", "--strict-mcp-config", "{\"disableAllHooks\":true}" })
            Assert.Contains(flag, args);
        Assert.DoesNotContain("--append-system-prompt", args);
        Assert.DoesNotContain("--allowedTools", args);
        Assert.DoesNotContain("--add-dir", args);
    }

    [Theory]
    [InlineData("https://example.com/v1", true)]
    [InlineData("http://example.com/v1", false)]
    [InlineData("https://example.com/v1?query=foo", false)]
    [InlineData("", false)]
    public void RequiresSecureApiEndpoint(string value, bool expected)
        => Assert.Equal(expected, ClipNameAgent.ApiAddressAllowed(value));

    [Theory]
    [InlineData("openai", "gpt-5.4-nano", "max_completion_tokens")]
    [InlineData("openai", "gemini-3.1-flash-lite", "max_tokens")]
    [InlineData("anthropic", "claude-haiku", "max_tokens")]
    public void ShortGenerationLimit(string kind, string model, string field)
    {
        Assert.InRange(ClipNameAgent.OutputLimit, 1, 256);
        Assert.Equal(field, ClipNameAgent.OutputLimitField(new(kind, "https://example.com", null), model));
    }

    [Fact]
    public async Task EmptyOversizedAndCancelledBatchesAreNotSent()
    {
        var settings = new AppSettings();
        Assert.Null(await ClipNameAgent.RunAsync(" ", settings, default));
        Assert.Null(await ClipNameAgent.RunAsync(new string('x', 6001), settings, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ClipNameAgent.RunAsync("cancelado", settings, new CancellationToken(true)));
    }
}

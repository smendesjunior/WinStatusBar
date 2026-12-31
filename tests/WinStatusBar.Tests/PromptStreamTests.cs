using WinStatusBar.Core.Ai;
using Xunit;

namespace WinStatusBar.Tests;

public class PromptStreamTests
{
    private const string Open = """data: {"choices":[{"delta":{"content":"part"}}]}""";
    private const string Claude = """data: {"type":"content_block_delta","delta":{"text":"part"}}""";
    private const string Local = """{"message":{"content":"part"},"done":false}""";

    private static Task<AgentPrompt.Result> Parse(string kind, string data)
        => ProviderStream.ReadAsync(new StringReader(data), kind, _ => { }, default);

    [Theory]
    [InlineData("openai", Open)]
    [InlineData("openai", Open + "\ndata: {oops\ndata: [DONE]")]
    [InlineData("openai", Open + "\ndata: {\"error\":{\"message\":\"failed\"}}")]
    [InlineData("openai", Open + "\ndata: {\"choices\":[{\"finish_reason\":\"length\"}]}\ndata: [DONE]")]
    [InlineData("anthropic", Claude)]
    [InlineData("anthropic", Claude + "\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"max_tokens\"}}\ndata: {\"type\":\"message_stop\"}")]
    [InlineData("ollama", Local)]
    [InlineData("ollama", Local + "\n{\"done\":true,\"done_reason\":\"length\"}")]
    public async Task IncompleteResponsesAreNotSuccessful(string kind, string data)
    {
        var result = await Parse(kind, data);
        Assert.Equal("part", result.Text);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    [Theory]
    [InlineData("openai", Open + "\ndata: [DONE]")]
    [InlineData("openai", Open + "\ndata: {\"choices\":[{\"finish_reason\":\"stop\"}]}")]
    [InlineData("anthropic", Claude + "\ndata: {\"type\":\"message_stop\"}")]
    [InlineData("ollama", Local + "\n{\"done\":true}")]
    public async Task ProtocolEndCompletesResponse(string kind, string data)
    {
        var result = await Parse(kind, data);
        Assert.Equal("part", result.Text);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task MeteringUsesProviderFiguresWhenAvailable()
    {
        var response = await Parse("openai", Open + "\n" + """
            data: {"choices":[],"usage":{"prompt_tokens":123,"completion_tokens":65,"prompt_tokens_details":{"cached_tokens":44},"completion_tokens_details":{"reasoning_tokens":21}}}
            data: [DONE]
            """);
        var json = CodexIAs.UsageReport.Json(response.Usage, new("text", [], null, null), "answer");
        Assert.False(json["estimated"]!.GetValue<bool>());
        Assert.Equal(188L, json["total_tokens"]!.GetValue<long>());
        Assert.Equal(44L, json["input_tokens_details"]!["cached_tokens"]!.GetValue<long>());
        Assert.Equal(21L, json["output_tokens_details"]!["reasoning_tokens"]!.GetValue<long>());
        var estimate = CodexIAs.UsageReport.Json(null, new("text", [], null, null), "answer");
        Assert.True(estimate["estimated"]!.GetValue<bool>());
        var local = await Parse("ollama", Local + "\n" + """{"done":true,"prompt_eval_count":127,"eval_count":3,"total_duration":43000000}""");
        Assert.Equal(43, local.Usage!.DurationMs);
        var claude = await Parse("anthropic", """
            data: {"type":"message_start","message":{"usage":{"input_tokens":10,"cache_read_input_tokens":4,"cache_creation_input_tokens":1}}}
            data: {"type":"content_block_delta","delta":{"text":"part"}}
            data: {"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":19}}
            data: {"type":"message_stop"}
            """);
        Assert.Equal(15, claude.Usage!.Input);
        Assert.Equal(19, claude.Usage.Output);
    }
}

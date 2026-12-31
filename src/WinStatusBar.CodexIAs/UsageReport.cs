using System.Text.Json.Nodes;
using WinStatusBar.Core.Ai;

namespace CodexIAs;

internal static class UsageReport
{
    internal static JsonObject Json(ProviderUsage? usage, Conversation conversation, string final)
    {
        // Compatibilidade com clientes que esperam os totais. A aproximação não mede faturamento nem velocidade.
        long input = usage?.Input ?? Math.Max(1, (conversation.Prompt.Length + conversation.History.Sum(h => (long)h.Content.Length)) / 4);
        long output = usage?.Output ?? Math.Max(1, final.Length / 4);
        var result = new JsonObject
        {
            ["input_tokens"] = input, ["output_tokens"] = output, ["total_tokens"] = input + output,
            ["estimated"] = usage?.Input is null || usage.Output is null
        };
        if (usage?.CachedInput is long cached)
            result["input_tokens_details"] = new JsonObject { ["cached_tokens"] = cached };
        if (usage?.CacheWrite is long written) result["cache_write_input_tokens"] = written;
        if (usage?.Reasoning is long reasoning)
            result["output_tokens_details"] = new JsonObject { ["reasoning_tokens"] = reasoning };
        if (usage?.DurationMs is long ms) result["duration_ms"] = ms;
        return result;
    }
}

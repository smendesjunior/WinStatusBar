using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinStatusBar.Core.Ai;

/// <summary>Contadores informados pelo provedor. Um contador ausente não significa zero.</summary>
public sealed record ProviderUsage(long? Input, long? Output, long? CachedInput, long? Reasoning, long? DurationMs, long? CacheWrite);

/// <summary>Uma resposta SSE (OpenAI/Anthropic) ou NDJSON (Ollama), inclusive os eventos sem texto.</summary>
internal sealed class ProviderStream(string kind, OllamaDesktopTools? native = null)
{
    private long? _input, _output, _cached, _reasoning, _duration, _written;
    private bool _finished;
    private string? _error;

    private static long? Number(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<long>(out long n) && n is >= 0 and <= int.MaxValue ? n : null;

    private void Measure(JsonObject usage)
    {
        _input = Number(usage["prompt_tokens"] ?? usage["input_tokens"]) ?? _input;
        _output = Number(usage["completion_tokens"] ?? usage["output_tokens"]) ?? _output;
        _cached = Number((usage["prompt_tokens_details"] as JsonObject)?["cached_tokens"]
            ?? usage["cache_read_input_tokens"] ?? usage["prompt_cache_hit_tokens"]) ?? _cached;
        _written = Number(usage["cache_creation_input_tokens"]) ?? _written;
        _reasoning = Number((usage["completion_tokens_details"] as JsonObject)?["reasoning_tokens"]) ?? _reasoning;
    }

    private ProviderUsage Usage()
    {
        // Anthropic separa a entrada não armazenada das leituras e gravações em cache.
        long? input = kind == "anthropic" ? _input + (_cached ?? 0) + (_written ?? 0) : _input;
        return new(input, _output, _cached, _reasoning, _duration, _written);
    }

    private void Stop(string? reason, bool terminal)
    {
        if (reason is "length" or "max_tokens" or "model_context_window_exceeded")
            _error = LocalizedText.T("Resposta incompleta. O modelo atingiu o limite de saída.");
        else if (reason is not (null or "stop" or "end_turn" or "stop_sequence") && !(reason == "tool_calls" && native?.HasCalls == true))
            _error = LocalizedText.T("Resposta incompleta. O provedor interrompeu a geração.");
        _finished |= terminal;
    }

    internal string? Piece(string line, bool strict = false)
    {
        string data = line;
        if (kind != "ollama")
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) return null;
            data = line[5..].Trim();
            if (data == "[DONE]" && kind != "anthropic") { _finished = true; return null; }
        }
        if (JsonNode.Parse(data) is not JsonObject n)
        {
            if (strict) throw new JsonException();
            return null;
        }
        if (n["error"] is { } err)
            throw new InvalidOperationException(err switch
            {
                JsonObject o when o["message"] is JsonValue mv && mv.TryGetValue<string>(out var message) => message,
                JsonValue v when v.TryGetValue<string>(out var text) => text,
                _ => err.ToJsonString(),
            });
        if (kind == "ollama")
        {
            native?.Read(n);
            if (n["done"]?.GetValue<bool>() == true)
            {
                Stop(n["done_reason"]?.GetValue<string>(), true);
                _input = Number(n["prompt_eval_count"]);
                _output = Number(n["eval_count"]);
                if (n["total_duration"] is JsonValue duration && duration.TryGetValue<long>(out var ns) && ns >= 0)
                    _duration = ns / 1_000_000;
            }
            return n["message"]?["content"]?.GetValue<string>();
        }
        if (n["usage"] is JsonObject usage) Measure(usage);
        if (kind == "anthropic")
        {
            switch (n["type"]?.GetValue<string>())
            {
                case "message_start":
                    if (n["message"]?["usage"] is JsonObject initial) Measure(initial);
                    break;
                case "content_block_delta": return n["delta"]?["text"]?.GetValue<string>();
                case "message_delta": Stop(n["delta"]?["stop_reason"]?.GetValue<string>(), false); break;
                case "message_stop": _finished = true; break;
                case "error": throw new JsonException();
            }
            return null;
        }
        if (n["choices"] is not JsonArray { Count: > 0 } choices) return null;
        if (choices[0] is not JsonObject first) throw new JsonException();
        if (first["finish_reason"] is { } finish) Stop(finish.GetValue<string>(), true);
        return first["delta"]?["content"]?.GetValue<string>();
    }

    internal static async Task<AgentPrompt.Result> ReadAsync(TextReader reader, string kind, Action<string> onText,
        CancellationToken ct, OllamaDesktopTools? native = null)
    {
        var stream = new ProviderStream(kind, native);
        var text = new StringBuilder();
        AgentPrompt.Result Result(string? error) => new(text.ToString().Trim(), null, error) { Usage = stream.Usage() };
        try
        {
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (stream.Piece(line, strict: true) is { Length: > 0 } part)
                {
                    text.Append(part);
                    onText(text.ToString());
                }
                if (stream._error is not null) return Result(stream._error);
                // O último bloco de uso da OpenAI pode vir depois do finish_reason.
                if (stream._finished && (kind is "anthropic" or "ollama" || line.EndsWith("[DONE]", StringComparison.Ordinal))) break;
            }
            ct.ThrowIfCancellationRequested();
            if (!stream._finished) return Result(LocalizedText.T("Resposta incompleta. A conexão terminou antes da confirmação do provedor."));
            return Result(text.ToString().Trim().Length == 0 && native?.HasCalls != true ? LocalizedText.T("Sem resposta") : null);
        }
        catch (OperationCanceledException) { return Result(LocalizedText.T("Interrompido")); }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        { return Result(LocalizedText.T("Resposta incompleta. O provedor enviou dados inválidos.")); }
        catch (Exception ex) { return Result(ex.Message); }
    }
}

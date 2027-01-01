using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinStatusBar.Core.Ai;

internal sealed class UsageReport
{
    private readonly HashSet<string> _cursors = new(StringComparer.Ordinal);
    internal static InvalidDataException Incomplete() => new("Relatório de uso incompleto ou inválido. Tente atualizar de novo.");

    internal (JsonObject Root, string? Next) Parse(string text)
    {
        JsonObject root;
        try { root = JsonNode.Parse(text) as JsonObject ?? throw Incomplete(); }
        catch (JsonException) { throw Incomplete(); }
        if (root["has_more"] is not JsonValue more || !more.TryGetValue<bool>(out var hasMore)
            || root["data"] is not JsonArray { Count: > 0 } data
            || data.Any(b => b is not JsonObject bucket || bucket["results"] is not JsonArray)) throw Incomplete();
        if (!hasMore) return (root, null);
        if (root["next_page"] is not JsonValue page || !page.TryGetValue<string>(out var token)
            || string.IsNullOrWhiteSpace(token) || token.Length > 4096 || !_cursors.Add(token) || _cursors.Count >= 20)
            throw Incomplete();
        return (root, token);
    }

    internal static long Count(JsonNode? node, bool optional = false)
    {
        if (optional && node is null) return 0;
        return node is JsonValue value && value.TryGetValue<long>(out var count) && count >= 0 ? count : throw Incomplete();
    }

    internal static decimal Cost(JsonNode? amount, JsonNode? currency)
    {
        if (currency is not null && !currency.ToString().Equals("usd", StringComparison.OrdinalIgnoreCase)) throw Incomplete();
        return decimal.TryParse(amount?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value) ? value : throw Incomplete();
    }
}

/// <summary>Uma leitura em andamento por credencial. Trocar ou remover a chave invalida até respostas que ignoram cancelamento.</summary>
public sealed class UsageReportCache
{
    public sealed record Snapshot(IReadOnlyList<ApiUsageDay>? Days = null, DateTimeOffset Updated = default,
        DateTimeOffset Attempted = default, string? Error = null);
    private readonly object _gate = new();
    private string? _identity;
    private CancellationTokenSource? _request;
    private Task? _pending;
    private Snapshot _current = new();
    public Snapshot Current { get { lock (_gate) return _current; } }

    public void Select(string? key)
    {
        string? identity = string.IsNullOrEmpty(key) ? null : Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
        lock (_gate)
        {
            if (_identity == identity) return;
            _identity = identity;
            _current = new();
            _pending = null;
            var previous = _request;
            _request = null;
            previous?.Cancel();
        }
    }

    public Task RefreshAsync(string key, Func<string, CancellationToken, Task<IReadOnlyList<ApiUsageDay>>> load)
    {
        lock (_gate)
        {
            Select(key);
            if (_identity is null) return Task.CompletedTask;
            if (_pending is not null) return _pending;
            var request = _request = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var task = _pending = completion.Task;
            _ = Run();
            return task;

            async Task Run()
            {
                try
                {
                    var days = await load(key, request.Token).ConfigureAwait(false);
                    request.Token.ThrowIfCancellationRequested();
                    var now = DateTimeOffset.Now;
                    lock (_gate)
                        if (ReferenceEquals(request, _request)) _current = new(days, now, now);
                }
                catch (Exception ex)
                {
                    lock (_gate)
                        if (ReferenceEquals(request, _request))
                            _current = _current with { Attempted = DateTimeOffset.Now, Error = ex is OperationCanceledException ? "Tempo de consulta esgotado." : ex.Message };
                }
                finally
                {
                    lock (_gate)
                        if (ReferenceEquals(request, _request)) { _pending = null; _request = null; }
                    request.Dispose();
                    completion.TrySetResult();
                }
            }
        }
    }
}

public static class UsageChartGeometry
{
    /// <summary>Índice zero segue o dia mais recente. Os demais representam datas UTC escolhidas.</summary>
    public static (int Index, bool Expired) Selection(IReadOnlyList<ApiUsageDay> days, DateOnly? chosen)
    {
        if (days.Count == 0) return (-1, false);
        if (chosen is null) return (0, false);
        for (int i = 0; i < days.Count; i++)
            if (DateOnly.FromDateTime(days[i].Date.UtcDateTime) == chosen) return (i + 1, false);
        return (0, true);
    }

    public static int Index(double x, double width, int count, bool bars)
    {
        if (count <= 1 || width <= 0) return 0;
        double index = bars ? Math.Floor(x / width * count) : Math.Round((x - 4) / Math.Max(1, width - 8) * (count - 1));
        return Math.Clamp((int)index, 0, count - 1);
    }

    public static double BarHeight(long requests, double max, double height) => requests <= 0 ? 0 : Math.Max(1, requests * height / max);
}

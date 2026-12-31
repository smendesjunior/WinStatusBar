using System.Globalization;
using System.Text.Json.Nodes;
namespace WinStatusBar.Core.Ai;

public sealed record DashboardSnapshot(IReadOnlyList<ApiUsageDay> Days, decimal? Balance, DateTimeOffset? Expiration, DateTimeOffset Updated, string? Account = null)
{
    public string? OrganizationId { get; init; }
    public string? ProjectId { get; init; }
    public Guid? ReadingId { get; init; }
}
public static class DashboardMetrics
{
    public static decimal Number(JsonNode? node)
    {
        string raw = node?.ToString() ?? "0";
        if (decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return value;
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var tiny) && tiny == 0) return 0;
        throw new FormatException("Valor numérico de uso não reconhecido.");
    }
    public static IReadOnlyList<ApiUsageDay> Days(string json)
    {
        var root = JsonNode.Parse(json);
        if (root?["has_more"]?.GetValue<bool>() == true) throw new InvalidOperationException("O painel retornou uma série parcial; selecione um período menor.");
        var data = root?["data"] as JsonArray ?? throw new FormatException("Formato de métricas não reconhecido.");
        return data.Select(bucket =>
        {
            var rows = bucket?["results"] as JsonArray ?? [];
            return new ApiUsageDay(DateTimeOffset.FromUnixTimeSeconds(bucket!["start_time"]!.GetValue<long>()),
                rows.Sum(r => (long)Number(r?["input_tokens"])), rows.Sum(r => (long)Number(r?["output_tokens"])),
                rows.Sum(r => Number(r?["amount"]?["value"])), rows.Sum(r => (long)Number(r?["num_model_requests"])));
        }).OrderBy(d => d.Date).ToList();
    }
    public static (decimal Balance, DateTimeOffset? Expiration) Credits(string json)
    {
        var root = JsonNode.Parse(json);
        if (root?["total_available"] is not { } available) throw new FormatException("Saldo não informado pelo painel.");
        DateTimeOffset? expiration = null;
        foreach (var grant in root?["grants"]?["data"] as JsonArray ?? [])
        {
            decimal remaining = grant?["grant_amount"] is not null ? Number(grant?["grant_amount"]) - Number(grant?["used_amount"]) : Number(grant?["amount"]?["remaining"]);
            if (remaining <= 0 || grant?["expires_at"] is null || grant?["is_scheduled"]?.GetValue<bool>() == true) continue;
            var date = DateTimeOffset.FromUnixTimeSeconds((long)Number(grant?["expires_at"]));
            if (expiration is null || date < expiration) expiration = date;
        }
        return (Number(available), expiration);
    }

    /// <summary>Variação agregada da organização. Só compara séries da mesma origem e dos dias UTC da execução.</summary>
    public static decimal? SpendSince(DashboardSnapshot? baseline, DashboardSnapshot? current, DateTimeOffset start,
        DateTimeOffset? end = null)
    {
        if (baseline is null || current is null || string.IsNullOrWhiteSpace(baseline.OrganizationId) ||
            baseline.OrganizationId != current.OrganizationId || baseline.ProjectId != current.ProjectId ||
            current.Updated < baseline.Updated || current.Updated < start || baseline.Updated > start ||
            end is { } last && current.Updated > last.AddHours(3)) return null;
        var from = start.UtcDateTime.Date;
        var until = (end ?? current.Updated).UtcDateTime.Date;
        bool InWindow(ApiUsageDay d) => d.Date.UtcDateTime.Date >= from && d.Date.UtcDateTime.Date <= until;
        if (baseline.Days.Any(InWindow) && current.Days.Any(InWindow))
        {
            decimal Cost(DashboardSnapshot s) => s.Days.Where(InWindow).Sum(d => d.Cost);
            long Requests(DashboardSnapshot s) => s.Days.Where(InWindow).Sum(d => d.Requests);
            decimal cost = Math.Max(0m, Cost(current) - Cost(baseline));
            return cost == 0m && Requests(current) > Requests(baseline) ? null : cost;
        }
        // Uma redução do saldo quando um crédito expirou não comprova consumo.
        if (baseline.Expiration <= current.Updated || current.Expiration <= current.Updated ||
            baseline.Days.Count != 0 || current.Days.Count != 0) return null;
        return baseline.Balance is { } b && current.Balance is { } c && c <= b ? b - c : null;
    }
}

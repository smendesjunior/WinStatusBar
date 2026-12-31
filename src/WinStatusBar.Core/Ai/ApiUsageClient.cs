using System.Net.Http.Headers;
using System.Text.Json.Nodes;
namespace WinStatusBar.Core.Ai;

public sealed record ApiUsageDay(DateTimeOffset Date, long Input, long Output, decimal Cost, long Requests = 0)
{
    public bool HasUsage { get; init; } = true;
    public bool HasCosts { get; init; } = true;
    public bool HasRequests { get; init; } = true;
}
public static class ApiUsageClient
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
    public static async Task<IReadOnlyList<ApiUsageDay>> ReadAsync(string key, CancellationToken ct, HttpClient? client = null)
    {
        var end = DateTimeOffset.UtcNow;
        var start = new DateTimeOffset(end.UtcDateTime.Date.AddDays(-29), TimeSpan.Zero);
        var days = Enumerable.Range(0, 30).Select(i => new ApiUsageDay(start.AddDays(i), 0, 0, 0) { HasUsage = false, HasCosts = false, HasRequests = false }).ToDictionary(d => d.Date.ToUnixTimeSeconds());
        foreach (string endpoint in new[] { "usage/completions", "costs" })
        {
            var report = new UsageReport();
            string? page = null;
            do
            {
                string url = $"https://api.openai.com/v1/organization/{endpoint}?start_time={start.ToUnixTimeSeconds()}&end_time={end.ToUnixTimeSeconds()}&bucket_width=1d&limit=30";
                if (page is not null) url += "&page=" + Uri.EscapeDataString(page);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using var response = await (client ?? Http).SendAsync(request, ct);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException(response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                    ? "A consulta exige uma chave administrativa com acesso a uso e custos da organização."
                    : $"Consulta indisponível (HTTP {(int)response.StatusCode}).");
                var (root, next) = report.Parse(await response.Content.ReadAsStringAsync(ct));
                foreach (var bucket in root["data"]!.AsArray())
                {
                    long time = UsageReport.Count(bucket!["start_time"]);
                    if (!days.TryGetValue(time, out var day)) throw UsageReport.Incomplete();
                    bool cost = endpoint == "costs";
                    bool requests = !day.HasUsage || day.HasRequests;
                    foreach (var result in bucket["results"]!.AsArray())
                    {
                        if (result is not JsonObject row) throw UsageReport.Incomplete();
                        if (cost)
                        {
                            if (row["amount"] is not JsonObject amount) throw UsageReport.Incomplete();
                            day = day with { Cost = day.Cost + UsageReport.Cost(amount["value"], amount["currency"]) };
                        }
                        else
                        {
                            requests &= row["num_model_requests"] is not null;
                            day = day with { Input = checked(day.Input + UsageReport.Count(row["input_tokens"])),
                                Output = checked(day.Output + UsageReport.Count(row["output_tokens"])),
                                Requests = checked(day.Requests + UsageReport.Count(row["num_model_requests"], optional: true)) };
                        }
                    }
                    days[time] = cost ? day with { HasCosts = true } : day with { HasUsage = true, HasRequests = requests };
                }
                page = next;
            } while (page is not null);
        }
        return days.Values.OrderBy(d => d.Date).ToList();
    }
}

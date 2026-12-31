using System.Text.Json;
using WinStatusBar.Core.Ai;
namespace WinStatusBar.Services;

internal static class OpenAiDashboardSession
{
    private static readonly string Cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinStatusBar", "OpenAiDashboard", "metrics.json");
    private static readonly string CreditCache = Path.Combine(Path.GetDirectoryName(Cache)!, "balance.json");
    // A retomada de tarefas calcula o gasto a partir de conjuntos completos. O menu pode mostrar o saldo antes.
    public static DashboardSnapshot? Current { get; private set; } = Read(Cache);
    public static DashboardSnapshot? Display { get; private set; } =
        Read(CreditCache) is { } credit && (Current is null || credit.Updated > Current.Updated) ? credit : Current;
    public static event Action? Changed;

    public static void Clear()
    {
        Display = Current = null;
        File.Delete(CreditCache);
        File.Delete(Cache);
        Changed?.Invoke();
    }

    private static DashboardSnapshot? Read(string path)
    {
        try { return JsonSerializer.Deserialize<DashboardSnapshot>(File.ReadAllText(path)); }
        catch { return null; }
    }

    public static void Publish(DashboardSnapshot snapshot, bool complete)
    {
        Display = snapshot;
        if (complete) Current = snapshot;
        Changed?.Invoke();
        Directory.CreateDirectory(Path.GetDirectoryName(Cache)!);
        File.WriteAllText(complete ? Cache : CreditCache, JsonSerializer.Serialize(snapshot));
        if (complete) File.Delete(CreditCache);
    }
}

/// <summary>Uma leitura por sincronização, sem reutilizar dados de relatórios de outra sessão.</summary>
internal sealed class DashboardReading
{
    private IReadOnlyList<ApiUsageDay>? _usage, _costs;
    private string? _account;
    private readonly Guid _readingId = Guid.NewGuid();
    private readonly Dictionary<string, (string? Organization, string? Project)> _identity = [];
    private DashboardSnapshot? _credit;
    public bool HasCredit => _credit is not null;
    public bool Complete => HasCredit && _usage is not null && _costs is not null;

    public static bool Accepts(Uri uri) => uri.Scheme == "https" && (uri.Host is "api.openai.com" or "platform.openai.com")
        && (uri.AbsolutePath == "/v1/dashboard/organization/usage/completions" || uri.AbsolutePath == "/v1/dashboard/organization/costs" || uri.AbsolutePath == "/v1/dashboard/billing/credit_grants");
    public DashboardSnapshot? Observe(Uri uri, string json, string? organization = null, string? project = null)
    {
        if (!Accepts(uri)) return null;
        var identity = Identity(json, organization, project);
        bool billing = uri.AbsolutePath.EndsWith("credit_grants");
        if (billing)
        {
            var (balance, expiration) = DashboardMetrics.Credits(json);
            _credit = new([], balance, expiration, DateTimeOffset.Now);
        }
        else if (uri.AbsolutePath.EndsWith("costs"))
        {
            _costs = DashboardMetrics.Days(json);
            var root = System.Text.Json.Nodes.JsonNode.Parse(json);
            _account = (root?["data"] as System.Text.Json.Nodes.JsonArray)?.SelectMany(b => b?["results"] as System.Text.Json.Nodes.JsonArray ?? []).Select(r => r?["organization_name"]?.GetValue<string>()).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        }
        else _usage = DashboardMetrics.Days(json);
        _identity[uri.AbsolutePath] = identity;
        if (_credit is null || _usage is null || _costs is null) return billing ? _credit : null;
        var dates = _usage.Select(d => d.Date).Union(_costs.Select(d => d.Date)).Order().ToList();
        var days = dates.Select(date =>
        {
            var usage = _usage.FirstOrDefault(d => d.Date == date);
            var cost = _costs.FirstOrDefault(d => d.Date == date);
            return new ApiUsageDay(date, usage?.Input ?? 0, usage?.Output ?? 0, cost?.Cost ?? 0, usage?.Requests ?? 0);
        }).ToList();
        bool verified = _identity.Count == 3 && identity.Organization is not null && _identity.Values.All(x => x == identity);
        return _credit with
        {
            Days = days, Account = _account, Updated = DateTimeOffset.Now, ReadingId = _readingId,
            OrganizationId = verified ? identity.Organization : null, ProjectId = verified ? identity.Project : null,
        };
    }

    private static (string? Organization, string? Project) Identity(string json, string? organization, string? project)
    {
        using var doc = JsonDocument.Parse(json);
        var organizations = new HashSet<string>(StringComparer.Ordinal);
        var projects = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(organization)) organizations.Add(organization);
        if (!string.IsNullOrWhiteSpace(project)) projects.Add(project);
        void Add(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object) return;
            if (element.TryGetProperty("organization_id", out var org) && org.ValueKind == JsonValueKind.String &&
                org.GetString() is { Length: > 0 } o) organizations.Add(o);
            if (element.TryGetProperty("project_id", out var proj) && proj.ValueKind == JsonValueKind.String &&
                proj.GetString() is { Length: > 0 } p) projects.Add(p);
        }
        Add(doc.RootElement);
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var bucket in data.EnumerateArray())
            {
                Add(bucket);
                if (bucket.TryGetProperty("results", out var rows) && rows.ValueKind == JsonValueKind.Array)
                    foreach (var row in rows.EnumerateArray()) Add(row);
            }
        return organizations.Count == 1 && projects.Count <= 1 ? (organizations.Single(), projects.SingleOrDefault()) : default;
    }
}

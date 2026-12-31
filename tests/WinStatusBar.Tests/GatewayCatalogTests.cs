using System.Text.Json;
using CodexIAs;
using CodexIAs.Providers;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Settings;
using Xunit;

namespace WinStatusBar.Tests;

[Collection("ApiModelAvailability")]
public class GatewayCatalogTests : IDisposable
{
    private readonly string _previous = ApiModelAvailability.FilePath;
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"wsb-teste-{Guid.NewGuid():N}.json");

    public GatewayCatalogTests() => ApiModelAvailability.FilePath = _file;

    public void Dispose()
    {
        ApiModelAvailability.FilePath = _previous;
        File.Delete(_file);
    }

    [Fact]
    public void AccountAndCredentialVersionAreIsolatedWithoutWritingTheKey()
    {
        var api = new AgentPrompt.ApiConfig("openai", "https://api.example/v1", "segredo-sintetico", "perfil-a");
        var scope = ApiModelAvailability.Scope(api);
        ApiModelAvailability.Record(scope, "a", ApiModelAvailability.Verdict.Refused);
        Assert.True(ApiModelAvailability.IsRefused(scope, "a"));
        Assert.False(ApiModelAvailability.IsRefused(ApiModelAvailability.Scope(api with { Profile = "perfil-b" }), "a"));
        Assert.False(ApiModelAvailability.IsRefused(ApiModelAvailability.Scope(api with { Key = "outra" }), "a"));
        Assert.DoesNotContain(api.Key!, File.ReadAllText(_file));
    }

    [Fact]
    public void ProfilesSurviveRenameAndSkipInvalidEntriesIndividually()
    {
        var one = new CustomApi { Name = "Igual", Resource = "WinStatusBar.CommandApi.a", BaseUrl = "https://a.example/v1" };
        var two = new CustomApi { Name = "Igual", Resource = "WinStatusBar.CommandApi.b", BaseUrl = "https://b.example/v1" };
        var list = ApiProvider.All([new CustomApi { BaseUrl = "sem-url" }, one, two]).Where(p => p.Label == "Igual").ToArray();
        Assert.Equal(2, list.Length);
        Assert.NotEqual(list[0].Name, list[1].Name);
        one.Name = "Renomeada";
        Assert.Equal(list[0].Name, ApiProvider.All([one]).Single(p => p.Label == "Renomeada").Name);
        Assert.DoesNotContain(ApiProvider.All([two]), p => p.Name == list[0].Name);
        one.BaseUrl = "https://outra.example/v1";
        Assert.DoesNotContain(ApiProvider.All([one]), p => p.Name == list[0].Name);
    }

    [Fact]
    public void RefreshingCatalogOnlyFiltersCachedRefusalsAndNeverRequiresInference()
    {
        var catalog = Enumerable.Range(1, 500).Select(i => new AgentPrompt.ModelOption($"modelo-{i}", $"Opção {i}", [], null)).ToList();
        for (int i = 1; i <= 3; i++)
        {
            var provider = new ApiProvider(new($"p{i}", "Exemplo", "openai", "https://api.example", $"perfil-{i}"));
            string scope = ApiModelAvailability.Scope(new("openai", "https://api.example", "segredo", $"perfil-{i}"));
            ApiModelAvailability.Record(scope, $"modelo-{i}", ApiModelAvailability.Verdict.Refused);
            for (int n = 0; n < 2; n++)
            {
                var listing = provider.BuildListing(catalog, scope);
                Assert.Equal(499, listing.Models.Count);
                Assert.Single(listing.Refused);
                Assert.DoesNotContain(listing.Models, m => m.Id == $"modelo-{i}");
                Assert.All(listing.Models, m => Assert.Equal(scope, m.ApiScope));
                var model = listing.Models[0];
                Assert.Equal(scope, JsonSerializer.Deserialize<AiModel>(JsonSerializer.Serialize(model))!.ApiScope);
                Assert.DoesNotContain(scope, JsonSerializer.Serialize(model with { ApiScope = null }));
            }
        }
        Assert.DoesNotContain("ProbeApiModelAsync(", RepoSource.Read("src", "WinStatusBar.CodexIAs", "Providers", "ApiProvider.cs"));
    }

    [Fact]
    public void RefusalsDistinguishEndpointAndExpire()
    {
        const string url = "https://api.example:8443/equipe/A";
        ApiModelAvailability.Record(url, "modelo", ApiModelAvailability.Verdict.Refused);
        Assert.True(ApiModelAvailability.IsRefused(url + "/", "modelo"));
        Assert.False(ApiModelAvailability.IsRefused("https://api.example:8444/equipe/A", "modelo"));
        Assert.False(ApiModelAvailability.IsRefused("https://api.example:8443/equipe/a", "modelo"));
        var map = JsonSerializer.Deserialize<Dictionary<string, ApiModelAvailability.Entry>>(File.ReadAllText(_file))!;
        string key = ApiModelAvailability.Key(url, "modelo");
        map[key] = map[key] with { At = DateTime.UtcNow.AddDays(-3) };
        File.WriteAllText(_file, JsonSerializer.Serialize(map));
        File.SetLastWriteTimeUtc(_file, DateTime.UtcNow.AddMinutes(-1));
        Assert.False(ApiModelAvailability.IsRefused(url, "modelo"));
    }

    [Fact]
    public void ConcurrentWriterMergesEvenWhenFileStampDidNotChange()
    {
        const string url = "https://api.example/v1";
        ApiModelAvailability.Record(url, "a", ApiModelAvailability.Verdict.Refused);
        var stamp = File.GetLastWriteTimeUtc(_file);
        var map = JsonSerializer.Deserialize<Dictionary<string, ApiModelAvailability.Entry>>(File.ReadAllText(_file))!;
        map[ApiModelAvailability.Key(url, "b")] = new("serviço", DateTime.UtcNow);
        File.WriteAllText(_file, JsonSerializer.Serialize(map));
        File.SetLastWriteTimeUtc(_file, stamp);
        ApiModelAvailability.Record(url, "c", ApiModelAvailability.Verdict.Refused);
        Assert.True(ApiModelAvailability.IsRefused(url, "b"));
    }
}

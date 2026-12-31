using System.Diagnostics;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Gemini;
using WinStatusBar.Core.Settings;
using Xunit;

namespace WinStatusBar.Tests;

public class AccountCredentialTests
{
    private const string Resource = "WinStatusBar.CommandApi.1234abcd";
    private const string Endpoint = "https://a.example.com/Org/v1/";

    private sealed class FakeVault : ApiCredentials.IVault
    {
        public Dictionary<string, string> Values { get; } = new();
        public bool FailAdd, FailDelete, IgnoreDelete, FailRead;
        public string[] Users(string resource) => FailRead ? throw new IOException() : Values.Keys.ToArray();
        public string Read(string resource, string user) => Values[user];
        public void Add(string resource, string user, string key)
        {
            if (FailAdd) throw new IOException();
            Values[user] = key;
        }
        public void Delete(string resource, string user)
        {
            if (FailDelete) throw new IOException();
            if (!IgnoreDelete) Values.Remove(user);
        }
    }

    [Fact]
    public void BindingIsLocalAndCannotFollowEditedSettings()
    {
        var vault = new FakeVault();
        vault.Values["api-key"] = "old-unbound";
        Assert.Null(ApiCredentials.Resolve(Resource, "openai", Endpoint, vault));
        ApiCredentials.Write(Resource, "openai", Endpoint, "a", vault);
        Assert.Single(vault.Values);
        Assert.Equal("a", ApiCredentials.Resolve(Resource, "openai", "https://A.EXAMPLE.com:443/Org/v1", vault)?.Key);
        foreach (var url in new[] { "https://b.example.com/Org/v1", "https://a.example.com:445/Org/v1", "https://a.example.com/org/v1",
            "http://a.example.com/Org/v1", "https://user@a.example.com/Org/v1", Endpoint + "?test", Endpoint + "#fragment" })
            Assert.Null(ApiCredentials.Resolve(Resource, "openai", url, vault));
        Assert.Null(ApiCredentials.Resolve(Resource, "anthropic", Endpoint, vault));
        Assert.Null(ApiCredentials.Resolve(Resource + "a", "openai", Endpoint, vault));
        Assert.Null(ApiCredentials.Resolve("WinStatusBar.AnthropicAdmin", "anthropic", Endpoint, vault));
        Assert.Throws<ArgumentException>(() => ApiCredentials.Write(Resource, "openai", "http://example.com", "secret", vault));
        ApiCredentials.Write(Resource, "openai", "http://127.0.0.1:4422/v1", "b", vault);
        Assert.Null(ApiCredentials.Resolve(Resource, "openai", Endpoint, vault));
        Assert.Equal("b", ApiCredentials.Resolve(Resource, "openai", "http://127.0.0.1:4422/v1", vault)?.Key);
    }

    [Fact]
    public void FixedKeysAreLimitedToEachBundledService()
    {
        var vault = new FakeVault();
        vault.Values["api-key"] = "provider";
        Assert.Null(ApiCredentials.Resolve("WinStatusBar.Ai.deepseek", "openai", Endpoint, vault));
        Assert.Null(ApiCredentials.Resolve("WinStatusBar.Ai.deepseek", "anthropic", "https://api.deepseek.com", vault));
        Assert.Equal("provider", ApiCredentials.Resolve("WinStatusBar.Ai.deepseek", "openai", "https://api.deepseek.com", vault)?.Key);
        Assert.False(ApiCredentials.IsOpenAi("anthropic", "https://api.openai.com/v1"));
        Assert.False(ApiCredentials.IsOpenAi("openai", "https://api.openai.com/v2"));
    }

    [Fact]
    public void VaultFailuresNeverReportSuccessOrDiscardThePreviousSecret()
    {
        var vault = new FakeVault();
        void Save(string? key) => ApiCredentials.Write(Resource, "openai", Endpoint, key, vault);
        Save("old");
        vault.FailAdd = true;
        Assert.ThrowsAny<Exception>(() => Save("new"));
        vault.FailAdd = false;
        vault.FailRead = true;
        Assert.Equal(ApiCredentials.State.Unavailable, ApiCredentials.Status(Resource, "openai", Endpoint, vault));
        Assert.ThrowsAny<Exception>(() => Save(null));
        vault.FailRead = false;
        vault.FailDelete = true;
        Assert.ThrowsAny<Exception>(() => Save(null));
        vault.FailDelete = false;
        vault.IgnoreDelete = true;
        Assert.ThrowsAny<Exception>(() => Save(null));
        Assert.Equal("old", Assert.Single(vault.Values).Value);
        vault.IgnoreDelete = false;
        Save(null);
        Assert.Empty(vault.Values);
        Assert.Equal(ApiCredentials.State.Absent, ApiCredentials.Status(Resource, "openai", Endpoint, vault));
    }

    [Fact]
    public void RemovingActiveProfileDoesNotSaveItBack()
    {
        var first = new CustomApi { Name = "A", BaseUrl = Endpoint, Resource = Resource };
        var last = new CustomApi { Name = "B", BaseUrl = Endpoint + "other", Resource = Resource + "b" };
        var s = new AppSettings { CustomApis = [first, last], CommandTarget = "api" };
        ApiProfiles.Select(s, first);
        ApiProfiles.Remove(s, first);
        Assert.Same(last, Assert.Single(s.CustomApis));
        Assert.Equal(last.Resource, s.ApiCredentialResource);
        Assert.Empty(s.ApiCredentialEndpoint);
        ApiProfiles.Remove(s, last);
        Assert.True(s.CustomApisMigrated);
        Assert.Empty(s.ApiBaseUrl);
        Assert.Empty(s.ApiName);
        Assert.NotEqual("api", s.CommandTarget);
        ApiProfiles.Save(s);
        Assert.Empty(s.CustomApis);
    }

    [Fact]
    public void GeminiSecretStaysInOneChild()
    {
        var api = new ProcessStartInfo();
        var oauth = new ProcessStartInfo();
        var other = new ProcessStartInfo();
        foreach (var p in new[] { api, oauth, other }) p.Environment["GEMINI_API_KEY"] = "external";
        GeminiCli.ConfigureAuthentication(api, true, "only-api", null);
        GeminiCli.ConfigureAuthentication(oauth, false, "never", "project");
        Assert.Equal("only-api", api.Environment["GEMINI_API_KEY"]);
        Assert.False(oauth.Environment.ContainsKey("GEMINI_API_KEY"));
        Assert.Equal("external", other.Environment["GEMINI_API_KEY"]);
        GeminiCli.ConfigureAuthentication(other, true, null, null);
        Assert.Equal("external", other.Environment["GEMINI_API_KEY"]);
        Assert.DoesNotContain("SetEnvironmentVariable", RepoSource.Read("src", "WinStatusBar", "Services", "AdditionalAiAccounts.cs"));
    }
}

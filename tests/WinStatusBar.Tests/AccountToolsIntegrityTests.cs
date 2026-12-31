using WinStatusBar.Core.Integration;
using Xunit;

namespace WinStatusBar.Tests;

public class AccountToolsIntegrityTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("wsb-test-tools-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Fixture(string dir, string name)
    {
        string path = Path.Combine(_dir, dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "fixture");
        return path;
    }

    [Fact]
    public void PackageWinsUnlessAnExplicitDevelopmentPathIsProvided()
    {
        string package = Fixture("AccountTools", "account-action.ps1");
        string source = Fixture("checkout", "account-action.ps1");
        Assert.Equal(package, AccountTools.ScriptPath(_dir, null));
        Assert.Equal(source, AccountTools.ScriptPath(_dir, Path.GetDirectoryName(source)));
        File.Delete(source);
        Assert.Equal(package, AccountTools.ScriptPath(_dir, Path.GetDirectoryName(source)));
        File.Delete(package);
        Assert.Null(AccountTools.ScriptPath(_dir, null));
        string view = RepoSource.Read("src", "WinStatusBar", "Views", "SettingsWindow.AccountConnections.cs");
        Assert.DoesNotContain("[CallerFilePath]", view);
    }

    [Fact]
    public void TheAccountHelperReceivesExactlyTheRuntimeCliEvenWithAlternativeVersions()
    {
        string script = Fixture("AccountTools", "account-action.ps1");
        string runtime = Fixture("selected version", "codex.exe");
        string alternate = Fixture("other version", "codex.exe");
        var launch = AccountTools.Launch(script, "codex", "login", runtime, null);
        Assert.Contains(script, launch.ArgumentList);
        Assert.Contains(runtime, launch.ArgumentList);
        Assert.DoesNotContain(alternate, launch.ArgumentList);
        Assert.Throws<ArgumentException>(() => AccountTools.Launch(script, "claude", "login", runtime, null));
        Assert.Throws<ArgumentException>(() => AccountTools.Launch(script, "codex", "login", "", null));
        string node = Fixture("selected version", "node.exe");
        string gemini = Fixture("gemini-cli", "index.js");
        var manage = AccountTools.Launch(script, "gemini", "manage", node, gemini);
        Assert.Contains(node, manage.ArgumentList);
        Assert.Contains(gemini, manage.ArgumentList);
        string helper = RepoSource.Read("tools", "accounts", "account-action.ps1");
        Assert.Contains("if ($CliPath)", helper);
        Assert.Contains("[string]::IsNullOrWhiteSpace", helper);
        Assert.DoesNotContain("Get-AppxPackage", helper);
    }
}

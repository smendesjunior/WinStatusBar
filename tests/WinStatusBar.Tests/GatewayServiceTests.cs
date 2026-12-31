using System.Text.Json.Nodes;
using CodexIAs;
using WinStatusBar.Core.Ai.Codex;
using Xunit;

namespace WinStatusBar.Tests;

public class GatewayServiceTests
{
    [Fact]
    public void OutOfOrderCommandsNeverShareResults()
    {
        var directory = Directory.CreateTempSubdirectory("wsb-teste-");
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        try
        {
            CodexIntegration.SaveCommand(new("verificar", false, "falha A", DateTime.Now, a), directory.FullName);
            CodexIntegration.SaveCommand(new("desligar", true, "ok B", DateTime.Now, b), directory.FullName);
            Assert.Equal("falha A", CodexIntegration.TakeCommand(a, "verificar", 1, directory.FullName)?.Mensagem);
            Assert.Equal("ok B", CodexIntegration.TakeCommand(b, "desligar", 0, directory.FullName)?.Mensagem);
            Assert.Null(CodexIntegration.TakeCommand(a, "verificar", 1, directory.FullName));
            CodexIntegration.SaveCommand(new("desligar", true, "ok", DateTime.Now, a), directory.FullName);
            Assert.Null(CodexIntegration.TakeCommand(a, "verificar", 0, directory.FullName));
            CodexIntegration.SaveCommand(new("verificar", true, "ok", DateTime.Now, a), directory.FullName);
            Assert.Null(CodexIntegration.TakeCommand(a, "verificar", 1, directory.FullName));
        }
        finally { directory.Delete(); }
    }

    [Fact]
    public void FailedHealthWithOwnedMutexIsDegradedAndNotMissing()
    {
        Assert.Equal(GatewayState.Unresponsive, GatewayHealth.Classify(null, true, false, "1.0", _ => true));
        Assert.Equal(GatewayState.Missing, GatewayHealth.Classify(null, false, true, "1.0", _ => true));
        Assert.Equal(GatewayState.Occupied, GatewayHealth.Classify(null, false, false, "1.0", _ => true));
        var health = new JsonObject { ["app"] = CodexIntegration.ProcessName, ["pid"] = 12, ["versao"] = "1.0", ["status"] = "ok" };
        Assert.Equal(GatewayState.OtherVersion, GatewayHealth.Classify(health, true, false, "1.1", _ => true));
        Assert.Equal(GatewayState.Occupied, GatewayHealth.Classify(health, true, false, "1.0", _ => false));
        Assert.Equal(GatewayState.Online, GatewayHealth.Classify(health, true, false, "1.0", pid => pid == 12));
    }

    [Fact]
    public void EmptyListIsReadOnlyAndNeverQueuesAnotherRefresh()
    {
        string source = RepoSource.Read("src", "WinStatusBar.CodexIAs", "Program.cs");
        string command = source[source.IndexOf("case \"modelos\":", StringComparison.Ordinal)..];
        command = command[..command.IndexOf("case \"sair\":", StringComparison.Ordinal)];
        Assert.DoesNotContain("CheckAsync(", command);
        Assert.DoesNotContain("Task.Run(", command);
    }

    [Fact]
    public void ComponentWaitsForItsOwnResult()
    {
        var body = ApiResumeSourceTests.Body(RepoSource.Read("src", "WinStatusBar", "Services", "CodexIasComponent.cs"),
            "public static async Task<CodexIntegration.CommandResult> RunAsync(string[] args, CancellationToken ct)");
        Assert.DoesNotContain("LoadCommand()", body);
        Assert.DoesNotContain("AddSeconds(-1)", body);
    }

    [Fact]
    public void StartsAreConfirmedAfterLaunch()
    {
        var body = ApiResumeSourceTests.Body(RepoSource.Read("src", "WinStatusBar", "Services", "CodexIasComponent.cs"),
            "public static async Task<bool> EnsureRunningAsync()");
        Assert.Contains("GatewayOnlineAsync()", body[body.IndexOf("Process.Start(", StringComparison.Ordinal)..]);
    }
}

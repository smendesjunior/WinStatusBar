using System.Text.RegularExpressions;
using Xunit;

namespace WinStatusBar.Tests;

/// <summary>
/// Ordem das etapas do instalador (o projeto de testes não referencia o WinStatusBar.Setup): uma instalação que falha
/// não pode deixar a barra fechada, abrir uma segunda barra nem desfazer a desinstalação pela metade.
/// </summary>
public class InstallerHardeningTests
{
    private static string Method(string source, string name)
    {
        var match = Regex.Match(source, @"\n    private static [\w<>\[\]\.]+ " + Regex.Escape(name) + @"\([^\n]*\)\s*\{(?<body>.*?)\n    \}", RegexOptions.Singleline);
        Assert.True(match.Success, name + " não encontrado");
        return match.Groups["body"].Value;
    }

    private static string Setup(string name) => Method(RepoSource.Read("src", "WinStatusBar.Setup", "Program.cs"), name);

    private static int At(string body, string text)
    {
        int at = body.IndexOf(text, StringComparison.Ordinal);
        Assert.True(at >= 0, "trecho não encontrado: " + text);
        return at;
    }

    [Fact]
    public void FailedReplaceReopensTheBarOnlyWhenItWasStopped()
    {
        // Pacote inválido: a barra nem foi fechada. Abrir outra faria a que está aberta mostrar as Configurações.
        string install = Setup("Install");
        int stopped = At(install, "stopped |= InstalledProcesses.Running(AppExe);");
        int reopen = At(install, "if (stopped && !InstallationFiles.HasPending(InstallDir) && File.Exists(AppExe) && !InstalledProcesses.Running(AppExe))");
        Assert.True(stopped < At(install, "StopRunningApp();") && At(install, "StopRunningApp();") < reopen);
        Assert.True(stopped < reopen);
        Assert.DoesNotContain("            if (File.Exists(AppExe))", install);
    }

    [Fact]
    public void FailureAfterTheFilesWereReplacedStillOpensTheBarOnQuietInstalls()
    {
        string install = Setup("Install");
        int replaced = At(install, "_filesReplaced = true;");
        int uninstaller = At(install, "}, Environment.ProcessPath!);");
        int emergency = At(install, "if (launch && !started && Receipt.LaunchRequested is null && File.Exists(AppExe))");
        Assert.True(uninstaller < replaced && replaced < emergency, "o desinstalador participa da mesma troca de arquivos");
        foreach (string step in new[] { "CreateShortcut(", "Registry.CurrentUser.CreateSubKey(UninstallKey)", "StartupService.Synchronize(true, AppExe" })
            Assert.True(At(install, step) < emergency, step + " dentro do try");
        // Na abertura de emergência, a ligação com o Codex já está gravada (instalação nova = desligada) e o erro segue (código 2).
        string tail = install[emergency..];
        int start = At(tail, "StartApp();"), rethrow = At(tail, "throw;");
        Assert.True(start < rethrow);
    }

    [Fact]
    public void PrerequisiteComesBeforeReplacementAndLaunchFollowsIntegration()
    {
        string install = Setup("Install");
        Assert.DoesNotContain("PrepareCodex();", install);
        int startup = At(install, "StartupService.Synchronize(true, AppExe");
        int claude = At(install, "ClaudeIntegrationInstaller.Install(CollectorExe)");
        int launch = At(install, "if (launch)\n            {\n                StartApp();".Replace("\n", install.Contains("\r\n") ? "\r\n" : "\n"));
        int webView = At(install, "EnsureWebView2();");
        Assert.True(startup < claude, "inicialização automática antes do Claude Code");
        Assert.True(claude < launch, "o Claude Code é ligado antes de a barra abrir (a barra também grava as configurações dele)");
        Assert.True(webView < At(install, "InstallationFiles.Replace(") && webView < launch);
        // O assistente conta 6 etapas: nenhuma some nem aparece com a troca de ordem.
        Assert.Equal(6, Regex.Matches(install, @"step\?\.Invoke\(").Count);
    }

    [Fact]
    public void UninstallRemovesTheSensorPermissionBeforeChangingAnything()
    {
        // Se a pessoa recusa o UAC, a desinstalação para com a barra aberta e o Codex ainda ligado.
        string uninstall = Setup("Uninstall");
        int permission = At(uninstall, "SensorPermissionTask.IsEnabled()");
        int refused = At(uninstall, "A desinstalação foi interrompida.");
        Assert.True(refused < At(uninstall, "--desligar"));
        Assert.True(refused < At(uninstall, "StopRunningApp();"));
        Assert.True(refused < At(uninstall, "ClaudeIntegrationInstaller.Uninstall()"));
        Assert.True(permission < refused);
    }

    [Fact]
    public void StopOnlyWaitsForAndKillsTheInstalledBarOfThisSession()
    {
        string stop = Setup("StopRunningApp");
        Assert.DoesNotContain("GetProcessesByName", stop);
        Assert.Contains("InstalledProcesses.Stop(AppExe,", stop);
        Assert.Contains("InstalledProcesses.Stop(GatewayExe,", stop);
        Assert.True(At(stop, "InstalledProcesses.Running(GatewayExe)") > At(stop, "InstalledProcesses.Stop(GatewayExe,"));
        Assert.DoesNotContain("catch", stop);
    }

    [Fact]
    public void SetupExitCodesStayTheSame()
    {
        string main = Setup("Main");
        Assert.Contains("if (!ownsMutex) return 3;", main);
        Assert.Contains("code = 2;", main);
        Assert.Contains("code = 0;", main);
        Assert.Contains("return 1;", main);
    }

    [Fact]
    public void SchtasksOutputIsReadWithoutBlockingTheTimeout()
    {
        string schtasks = Method(RepoSource.Read("src", "WinStatusBar.Core", "Integration", "StartupService.cs"), "Schtasks");
        Assert.DoesNotContain("ReadToEnd()", schtasks);
        Assert.Equal(2, Regex.Matches(schtasks, @"\.ReadToEndAsync\(\)").Count);
        Assert.True(schtasks.LastIndexOf(".ReadToEndAsync()", StringComparison.Ordinal) < At(schtasks, "p.WaitForExit(15000)"));
        Assert.Contains("p.Kill(entireProcessTree: true)", schtasks);
        Assert.Contains("return exited ? p.ExitCode : -1;", schtasks);
    }
}

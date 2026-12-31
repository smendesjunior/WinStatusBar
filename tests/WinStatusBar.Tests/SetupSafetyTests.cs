using System.ComponentModel;
using System.IO.Compression;
using WinStatusBar.Core.Integration;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class SetupSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "WinStatusBar.Tests", Guid.NewGuid().ToString("N"));
    private string AppDir => Path.Combine(_root, "app");
    private string Exe => Path.Combine(AppDir, "WinStatusBar.exe");
    private string State => Path.Combine(_root, "integracao.json");
    private string Config => Path.Combine(_root, "config.toml");
    private const string Gateway = "openai_base_url = 'http://127.0.0.1:11435/v1'";

    public SetupSafetyTests()
    {
        Directory.CreateDirectory(AppDir);
        File.WriteAllText(Exe, "old");
    }
    public void Dispose() => Directory.Delete(_root, true);

    private static MemoryStream Package()
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry("WinStatusBar.exe").Open())) writer.Write("new");
        ms.Position = 0;
        return ms;
    }

    [Fact]
    public void InterruptionAtEachMoveRecoversPreviousGenerationBeforeAcceptingAnotherPackage()
    {
        // Dois arquivos trocados, um novo e um obsoleto. Inclui a interrupção imediatamente antes do commit.
        for (int interruption = 0; interruption <= 6; interruption++)
        {
            string id = Guid.NewGuid().ToString("N");
            string stage = AppDir + ".stage-" + id;
            Directory.CreateDirectory(Path.Combine(stage, "sub"));
            File.WriteAllText(Path.Combine(stage, "WinStatusBar.exe"), "new");
            File.WriteAllText(Path.Combine(stage, "sub", "new.dll"), "new");
            File.WriteAllText(Path.Combine(stage, "library.dll"), "new");
            File.WriteAllText(Path.Combine(AppDir, "library.dll"), "old");
            File.WriteAllText(Path.Combine(AppDir, "obsolete.dll"), "old");
            int moves = 0;
            Assert.Throws<OperationCanceledException>(() => InstallationFiles.Apply(AppDir, id, (from, to) =>
            {
                if (interruption == 0) throw new OperationCanceledException();
                File.Move(from, to);
                if (++moves == interruption) throw new OperationCanceledException();
            }));
            Assert.True(InstallationFiles.HasPending(AppDir));
            using var invalid = new MemoryStream([1, 2, 3]);
            int stops = 0;
            Assert.Throws<InvalidDataException>(() => InstallationFiles.Replace(invalid, AppDir, () => stops++));
            Assert.Equal(1, stops);
            Assert.False(InstallationFiles.HasPending(AppDir));
            Assert.Equal("old", File.ReadAllText(Exe));
            Assert.Equal("old", File.ReadAllText(Path.Combine(AppDir, "library.dll")));
            Assert.Equal("old", File.ReadAllText(Path.Combine(AppDir, "obsolete.dll")));
            Assert.False(File.Exists(Path.Combine(AppDir, "sub", "new.dll")));
            Assert.Single(Directory.GetDirectories(_root));
        }
    }

    [Fact]
    public void DamagedBackupBlocksRecoveryAndPreservesEvidence()
    {
        string id = Guid.NewGuid().ToString("N");
        string stage = AppDir + ".stage-" + id;
        string saved = Path.Combine(AppDir + ".previous-" + id, "WinStatusBar.exe");
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(stage, "WinStatusBar.exe"), "new");
        Assert.Throws<OperationCanceledException>(() => InstallationFiles.Apply(AppDir, id, (from, to) =>
        {
            File.Move(from, to);
            throw new OperationCanceledException();
        }));
        File.WriteAllText(saved, "damaged");
        using var package = Package();
        Assert.Throws<InvalidDataException>(() => InstallationFiles.Replace(package, AppDir, () => { }));
        Assert.True(InstallationFiles.HasPending(AppDir));
        Assert.True(File.Exists(saved));
        Assert.True(Directory.Exists(stage));
        File.WriteAllText(saved, "old");
        InstallationFiles.Replace(package, AppDir, () => { });
        Assert.Equal("new", File.ReadAllText(Exe));
        Assert.False(InstallationFiles.HasPending(AppDir));
    }

    [Fact]
    public void CorruptBackupCannotReplaceAnIdenticalIntactLauncher()
    {
        string id = Guid.NewGuid().ToString("N");
        string stage = AppDir + ".stage-" + id;
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(stage, "WinStatusBar.exe"), "old");
        Assert.Throws<OperationCanceledException>(() => InstallationFiles.Apply(AppDir, id, (from, to) =>
        {
            File.Move(from, to);
            if (to == Exe) throw new OperationCanceledException();
        }));
        File.WriteAllText(Path.Combine(AppDir + ".previous-" + id, "WinStatusBar.exe"), "damaged");
        using var package = Package();
        Assert.Throws<InvalidDataException>(() => InstallationFiles.Replace(package, AppDir, () => { }));
        Assert.Equal("old", File.ReadAllText(Exe));
        Assert.True(InstallationFiles.HasPending(AppDir));
    }

    [Fact]
    public void WizardDoesNotClaimUnchangedFilesWhenRecoveryIsPending()
    {
        string text = SetupErrorText.Explain(new IOException(), hadInstall: true, filesReplaced: false, recoveryPending: true);
        Assert.Contains("recuperação", text);
        Assert.DoesNotContain("Nada foi alterado", text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KillDeniedOrTimeoutPreventsReplacement(bool denied)
    {
        using var package = Package();
        Assert.Throws<InvalidOperationException>(() => InstallationFiles.Replace(package, AppDir, () =>
            InstalledProcesses.StopAndVerify(() => { if (denied) throw new Win32Exception(5); }, () => false, () => false)));
        Assert.Equal("old", File.ReadAllText(Exe));
        Assert.Single(Directory.GetDirectories(_root));
    }

    [Fact]
    public void OnlyTheExactExecutableOfThisUserAndSessionCanBeStopped()
    {
        bool Own(string? path, int session = 1, string? owner = "sid") =>
            InstalledProcesses.IsTarget(path, session, owner, Exe, 1, "sid");
        Assert.True(Own(Exe.ToUpperInvariant()));
        Assert.False(Own(Exe, 2));
        Assert.False(Own(Exe, owner: null));
        Assert.False(Own(Exe, owner: "other"));
        Assert.False(Own(null));
        Assert.False(Own(Path.Combine(AppDir + "-dev", "WinStatusBar.exe")));
        Assert.False(Own(Path.Combine(AppDir, "dev", "WinStatusBar.exe")));
        Assert.NotEqual(InstalledProcesses.ExitEvent("quit", Exe), InstalledProcesses.ExitEvent("quit", Exe + "-dev"));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("{\"Ligado\":\"false\"}")]
    [InlineData("{\"Ligado\":false}")]
    [InlineData(null)]
    public void CannotConfirmDisabledIntegrationLeavesDataAlone(string? state)
    {
        if (state is not null) File.WriteAllText(State, state);
        File.WriteAllText(Config, Gateway);
        Assert.Throws<InvalidOperationException>(() => CodexRemoval.EnsureRestored(State, Config, () => throw new Exception()));
        Assert.Equal(Gateway, File.ReadAllText(Config));
        if (state is not null) Assert.Equal(state, File.ReadAllText(State));
    }

    [Fact]
    public void MissingFailedOrMisleadingHelperPreservesRecoveryData()
    {
        File.WriteAllText(State, """{"Ligado":true,"Copia":"backup"}""");
        File.WriteAllText(Config, Gateway);
        foreach (var error in new Exception[] { new FileNotFoundException(), new TimeoutException(), new InvalidOperationException() })
        {
            Assert.Throws<InvalidOperationException>(() => CodexRemoval.EnsureRestored(State, Config, () => throw error));
            Assert.Contains("backup", File.ReadAllText(State));
        }
        Assert.Throws<InvalidOperationException>(() => CodexRemoval.EnsureRestored(State, Config, () => { }));
        Assert.Throws<InvalidOperationException>(() => CodexRemoval.EnsureRestored(State, Config,
            () => File.WriteAllText(State, """{"Ligado":false}""")));
        Assert.True(File.Exists(State + ".uninstall-backup"));
        Assert.Contains("backup", File.ReadAllText(State + ".uninstall-backup"));
    }

    [Fact]
    public void DeletedConfigurationDoesNotCountAsAConfirmedRestore()
    {
        File.WriteAllText(State, """{"Ligado":true}""");
        File.WriteAllText(Config, Gateway);
        Assert.Throws<InvalidOperationException>(() => CodexRemoval.EnsureRestored(State, Config, () =>
        {
            File.WriteAllText(State, """{"Ligado":false}""");
            File.Delete(Config);
        }));
        Assert.True(File.Exists(State + ".uninstall-backup"));
        Assert.Throws<InvalidOperationException>(() => CodexRemoval.EnsureRestored(State, Config, () => { }));
    }

    [Fact]
    public void VerifiedRestorationOrAbsentIntegrationAllowsUninstall()
    {
        CodexRemoval.EnsureRestored(State, Config, () => throw new Exception());
        File.WriteAllText(State, """{"Ligado":true}""");
        File.WriteAllText(Config, Gateway);
        CodexRemoval.EnsureRestored(State, Config, () =>
        {
            File.WriteAllText(State, """{"Ligado":false}""");
            File.WriteAllText(Config, "openai_base_url = 'https://example.test/v1'");
        });
        Assert.False(File.Exists(State + ".uninstall-backup"));
    }
}

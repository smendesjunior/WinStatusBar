using WinStatusBar.Core.Settings;
using Xunit;

namespace WinStatusBar.Tests;

[Collection("SettingsServiceCollection")]
public sealed class PreferencesIntegrityTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("wsb-test-preferences-").FullName;
    private string Cloud => Path.Combine(_dir, "cloud", "configuracoes.json");

    public PreferencesIntegrityTests()
    {
        SettingsService.CloudSettingsPathOverride = () => Cloud;
        SettingsService.DataDirOverride = Path.Combine(_dir, "computer-a");
    }

    public void Dispose()
    {
        SettingsService.DataDirOverride = null;
        SettingsService.CloudSettingsPathOverride = null;
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void AnOlderComputerCannotReplaceTheOnlyCurrentBackup()
    {
        var a = new SettingsService();
        a.Load();
        a.ExpireRestoreWait();
        a.Save();
        SettingsService.DataDirOverride = Path.Combine(_dir, "computer-b");
        var b = new SettingsService();
        b.Load();
        Assert.True(b.RestoredFromCloud);
        SettingsService.DataDirOverride = Path.Combine(_dir, "computer-a");
        a.Current.Scale = 1.4;
        a.Save();
        string latest = File.ReadAllText(Cloud);
        SettingsService.DataDirOverride = Path.Combine(_dir, "computer-b");
        b.Current.Scale = 1.1;
        b.Save();
        Assert.Equal(latest, File.ReadAllText(Cloud));
        Assert.NotNull(b.CloudBackupIssue);
        string other = File.ReadAllText(SettingsService.SettingsPath);
        var restarted = new SettingsService();
        restarted.Load();
        restarted.Current.Scale = 1.15;
        restarted.Save();
        Assert.Equal(latest, File.ReadAllText(Cloud));
        var versions = Directory.GetFiles(Path.GetDirectoryName(Cloud)!, "*.json", SearchOption.AllDirectories).Select(File.ReadAllText);
        Assert.Contains(other, versions);
        Assert.Contains(File.ReadAllText(SettingsService.SettingsPath), versions);
    }

    [Fact]
    public void CloudFailureIsVisibleAfterALocalSaveAndRecoveryClearsTheWarning()
    {
        var service = new SettingsService();
        service.Load();
        service.ExpireRestoreWait();
        service.Save();
        Assert.Null(service.CloudBackupIssue);
        using (File.Open(Cloud, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            service.Current.Scale = 1.3;
            service.Save();
            Assert.NotNull(service.CloudBackupIssue);
            Assert.Contains("1.3", File.ReadAllText(SettingsService.SettingsPath));
        }
        service.Save();
        Assert.Null(service.CloudBackupIssue);
        Assert.Equal(File.ReadAllText(SettingsService.SettingsPath), File.ReadAllText(Cloud));
    }

    [Fact]
    public void RestartAfterTemporaryFailureResumesOnlyAtTheConfirmedDestination()
    {
        var first = new SettingsService();
        first.Load();
        first.ExpireRestoreWait();
        first.Save();
        string other = Path.Combine(_dir, "other.json");
        File.Copy(Cloud, other);
        using (File.Open(Cloud, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            first.Current.Scale = 1.3;
            first.Save();
            Assert.NotNull(first.CloudBackupIssue);
        }
        var restart = new SettingsService();
        restart.Load();
        SettingsService.CloudSettingsPathOverride = () => other;
        restart.Save();
        Assert.NotNull(restart.CloudBackupIssue);
        Assert.Equal(File.ReadAllText(Cloud), File.ReadAllText(other));
        SettingsService.CloudSettingsPathOverride = () => Cloud;
        restart.Save();
        Assert.Null(restart.CloudBackupIssue);
        Assert.Equal(File.ReadAllText(SettingsService.SettingsPath), File.ReadAllText(Cloud));
    }

    [Fact]
    public void RestoredMachineSpecificFieldsDoNotInvalidateCloudBaseOnRestart()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Cloud)!);
        File.WriteAllText(Cloud, """{"GpuAdapter":"GPU A","NetworkInterface":"Ethernet","Scale":1.2}""");
        var service = new SettingsService();
        service.Load();
        Assert.True(service.RestoredFromCloud);
        var restart = new SettingsService();
        restart.Load();
        Assert.Null(restart.Current.GpuAdapter);
        restart.Current.Scale = 1.4;
        restart.Save();
        Assert.Null(restart.CloudBackupIssue);
        Assert.Equal(File.ReadAllText(SettingsService.SettingsPath), File.ReadAllText(Cloud));
    }

    [Fact]
    public void InvalidDurationAffectsOnlyThatFieldAcrossRestarts()
    {
        Directory.CreateDirectory(SettingsService.DataDir);
        File.WriteAllText(SettingsService.SettingsPath, """{"SyncSettings":false,"LocalModelKeepAlive":"256204778h49m","Scale":1.35}""");
        var prefs = new SettingsService();
        Assert.Equal("5m", prefs.Load().LocalModelKeepAlive);
        prefs.Current.LocalModelKeepAlive = new string('9', 400);
        prefs.Save();
        var persisted = new SettingsService().Load();
        Assert.Equal("5m", persisted.LocalModelKeepAlive);
        Assert.Equal(1.35, persisted.Scale);
    }

    [Fact]
    public void SavingANotificationKeepsExternalGpuAndQuotaChanges()
    {
        var service = new SettingsService();
        service.Load();
        service.Current.SyncSettings = false;
        service.Current.GpuAdapter = "A";
        service.Save();
        int revision = service.RestoreRevision;
        service.Current.GpuAdapter = "B";
        service.Current.QuotaMode = QuotaDisplay.Used;
        service.Save();
        Assert.True(service.TryChangeWindow(revision, s => s.Notifications = false));
        var saved = new SettingsService().Load();
        Assert.False(saved.Notifications);
        Assert.Equal("B", saved.GpuAdapter);
        Assert.Equal(QuotaDisplay.Used, saved.QuotaMode);
        var window = RepoSource.Read("src", "WinStatusBar", "Views", "SettingsWindow.xaml.cs");
        Assert.DoesNotContain("TrySaveWindow(", window);
        Assert.Contains("if (_dirtyControls.Contains(GpuBox))", window);
        Assert.Contains("if (_dirtyControls.Contains(QuotaModeBox))", window);
        Assert.DoesNotContain("StartupService.IsEnabled(", window);
    }
}

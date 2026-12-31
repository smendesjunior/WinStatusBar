using WinStatusBar.Core.Integration;
using Xunit;

namespace WinStatusBar.Tests;

public class StartupIntegrityTests
{
    private const string Sid = "S-1-5-21-111-222-333-1001", Other = "S-1-5-21-111-222-333-1002";
    private const string User = @"TEST\A", Exe = @"C:\Test A\WinStatusBar.exe";
    private static string Name => StartupService.NameFor(Sid);

    private sealed class Fixture : StartupService.IEntries
    {
        public readonly Dictionary<string, string> Tasks = new();
        public readonly List<string> Changes = [];
        public string? Run { get; set; }
        public bool FailLookup, BlockCreate;
        public string? Read(string name) => FailLookup ? throw new IOException("busy") : Tasks.GetValueOrDefault(name);
        public bool Create(string name, string user, string exe)
        {
            Changes.Add(name);
            return !BlockCreate && Tasks.TryAdd(name, StartupService.TaskXml(user, exe));
        }
        public void Remove(string name) { Changes.Add(name); Tasks.Remove(name); }
        public void Enable(string name) { Changes.Add(name); Tasks[name] = Tasks[name].Replace("<Enabled>false", "<Enabled>true"); }
        public bool Apply(bool wanted = true, bool explicitly = false) =>
            StartupService.Reconcile(this, Sid, User, Exe, wanted, explicitly);
    }

    [Fact]
    public void ADisabledTaskDoesNotCauseARunFallbackOrAutomaticReactivation()
    {
        var entries = new Fixture();
        entries.Tasks[Name] = StartupService.TaskXml(Sid, Exe).Replace("<Settings>", "<Settings><Enabled>false</Enabled>");
        Assert.False(entries.Apply());
        Assert.Empty(entries.Changes);
        Assert.Null(entries.Run);
        Assert.True(entries.Apply(explicitly: true));
        Assert.Equal(new[] { Name }, entries.Changes);
    }

    [Fact]
    public void FailureIsRetriedWithoutAssumingTheTaskIsAbsent()
    {
        var entries = new Fixture { FailLookup = true };
        Assert.Throws<IOException>(() => entries.Apply());
        Assert.Empty(entries.Changes);
        Assert.Null(entries.Run);
        entries.FailLookup = false;
        Assert.True(entries.Apply());
        Assert.Single(entries.Changes);
    }

    [Fact]
    public void LegacyMigrationRequiresMatchingPrincipalTriggerAndAction()
    {
        Assert.NotEqual(Name, StartupService.NameFor(Other));
        var entries = new Fixture();
        string owned = StartupService.TaskXml(User, Exe);
        entries.Tasks["WinStatusBar"] = owned;
        Assert.True(entries.Apply());
        Assert.False(entries.Tasks.ContainsKey("WinStatusBar"));
        Assert.True(entries.Tasks.ContainsKey(Name));
        Assert.False(entries.Apply(false));
        Assert.Empty(entries.Tasks);
        foreach (string foreign in new[] { StartupService.TaskXml(Other, Exe), StartupService.TaskXml(User, @"D:\Elsewhere\WinStatusBar.exe"),
            owned.Replace("--startup", "--other"), owned.Replace("LogonTrigger", "BootTrigger"),
            owned.Replace("<Enabled>true</Enabled><UserId>TEST\\A", "<Enabled>true</Enabled><UserId>TEST\\B") })
        {
            var collision = new Fixture { Run = "foreign" };
            collision.Tasks["WinStatusBar"] = foreign;
            collision.Tasks[Name] = foreign;
            Assert.False(collision.Apply());
            Assert.False(collision.Apply(false));
            Assert.Empty(collision.Changes);
            Assert.All(collision.Tasks.Values, value => Assert.Equal(foreign, value));
            Assert.Equal("foreign", collision.Run);
        }
    }

    [Fact]
    public void AForeignLegacyTaskDoesNotBlockAnotherUsersRegistration()
    {
        var entries = new Fixture();
        entries.Tasks["WinStatusBar"] = StartupService.TaskXml(Other, Exe);
        Assert.True(entries.Apply());
        Assert.False(entries.Apply(false));
        Assert.Equal("WinStatusBar", Assert.Single(entries.Tasks).Key);
    }

    [Fact]
    public void RunFallbackOnlyReplacesOurOwnRegistration()
    {
        var entries = new Fixture { BlockCreate = true };
        Assert.True(entries.Apply());
        Assert.Equal($"\"{Exe}\" --startup", entries.Run);
        Assert.False(entries.Apply(false));
        Assert.Null(entries.Run);
    }
}

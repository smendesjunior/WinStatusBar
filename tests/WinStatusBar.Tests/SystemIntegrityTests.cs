using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Integration;
using WinStatusBar.Core.Metrics;
using Xunit;

namespace WinStatusBar.Tests;

public class SystemIntegrityTests
{
    [Fact] public void DriverSelectionPinsTheConfirmedRevision()
    {
        var id = Guid.NewGuid();
        var selected = new HashSet<string> { WindowsUpdateIdentity.DriverKey(id.ToString(), 1) };
        Assert.False(selected.Remove(WindowsUpdateIdentity.DriverKey(id.ToString(), 2)));
        Assert.NotEmpty(selected);
        Assert.True(selected.Remove(WindowsUpdateIdentity.DriverKey(id.ToString("B"), 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowsUpdateIdentity.DriverKey(id.ToString(), -1));
    }

    [Fact] public void AnotherElevatedAccountMayNotChangeTheTask()
    {
        int changed = 0;
        string sid = "S-1-5-21-123-123-123-999";
        Assert.Equal(SensorPermissionTask.DifferentAccount,
            SensorPermissionTask.ForSameAccount(sid, sid + "1", () => changed++));
        Assert.Equal(0, changed);
        Assert.Equal(0, SensorPermissionTask.ForSameAccount(sid, sid, () => changed++));
        Assert.Equal(1, changed);
    }

    [Fact] public void SensorPackageRejectsChangesAfterHashing()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string src = Directory.CreateDirectory(Path.Combine(dir.FullName, "source")).FullName;
            string dst = Directory.CreateDirectory(Path.Combine(dir.FullName, "target")).FullName;
            string file = Path.Combine(src, SensorPermissionTask.ExecutableName);
            File.WriteAllText(file, "A");
            var package = SensorPackage.Capture(src);
            File.WriteAllText(file, "B");
            Assert.Throws<IOException>(() => package.Stage(dst, p => Directory.CreateDirectory(p)));
            Assert.Empty(Directory.GetDirectories(dst));
            File.WriteAllText(file, "A");
            string verified = package.Stage(dst, p => Directory.CreateDirectory(p));
            Assert.Equal("A", File.ReadAllText(verified));
            Assert.Equal(verified, package.Stage(dst, p => Directory.CreateDirectory(p)));
            File.WriteAllText(verified, "bad");
            Assert.Throws<IOException>(() => package.Stage(dst, p => Directory.CreateDirectory(p)));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OldSensorTaskSurvivesRegisterOrRunFailure(bool registerFailure)
    {
        var state = "old:running";
        Assert.Throws<IOException>(() => SensorPermissionTask.ReplaceTask(
            () => { if (registerFailure) throw new IOException(); state = "new:registered"; },
            () => { state = "new:stopped"; throw new IOException(); },
            () => { Assert.False(registerFailure); state = "old:running"; }));
        Assert.Equal("old:running", state);
    }

    [Fact] public void AnUnchangedValueIsOnlyConfirmedOnTheSamePowerPlan()
    {
        Guid active = Guid.NewGuid();
        Assert.Throws<InvalidOperationException>(() => WindowsPowerPreferences.WriteChecked(40,
            () => active, id => { active = Guid.NewGuid(); return 40; },
            (id, value) => Assert.Fail("Unexpected write"), id => Assert.Fail("Unexpected activation")));
    }

    [Fact] public void AChangedPlanIsNeverReactivated()
    {
        Guid first = Guid.NewGuid(), active = first;
        uint value = 20;
        int activations = 0;
        Assert.Throws<PartialPowerChangeException>(() => WindowsPowerPreferences.WriteChecked(40, () => active,
            id => value, (id, v) => { value = v; active = Guid.NewGuid(); }, id => activations++));
        Assert.Equal(0, activations);
        Assert.NotEqual(first, active);
    }

    [Fact] public void FailureAfterPowerWriteIsPartialAndDoesNotClobberAnotherEdit()
    {
        Guid active = Guid.NewGuid();
        uint value = 20;
        Assert.Throws<PartialPowerChangeException>(() => WindowsPowerPreferences.WriteChecked(40, () => active,
            id => value, (id, v) => value = v, id => { value = 50; throw new IOException(); }));
        Assert.Equal(50u, value);
    }

    [Theory]
    [InlineData("B", "C", 0, DesktopStatus.Blocked)]
    [InlineData("A", "C", 1, DesktopStatus.Partial)]
    [InlineData("A", "A", 1, DesktopStatus.Done)]
    public void AudioMutationIsBoundToOneDevice(string beforeApply, string after, int expectedWrites, string expected)
    {
        string[] ids = [beforeApply, after];
        int index = 0, writes = 0;
        var result = AudioEndpointChange.Apply("A", () => ids[index++], () => { writes++; return new("ok"); });
        Assert.Equal(expectedWrites, writes);
        Assert.Equal(expected, result.Outcome());
    }
}

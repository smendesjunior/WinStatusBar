using System.Security.Cryptography;
using WinStatusBar.Automation;
using WinStatusBar.Core.Ai;
using WinStatusBar.ExecutorExpansion;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class AuditFileTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("wsb-files-");
    private string At(string name) => Path.Combine(_temp.FullName, name);
    public void Dispose() => _temp.Delete(true);

    [Fact]
    public async Task DirectVerifiedRenameEnforcesThePlanAndChecksTheActualSource()
    {
        string from = At("área.txt"), to = At("saída.txt");
        string other = Path.Combine(_temp.CreateSubdirectory("sub").FullName, "b.txt");
        File.WriteAllText(from, "abc");
        var request = new DesktopActionRequest("file", Op: "rename", Path: from, To: other, Scope: "verified",
            Value: Convert.ToHexString(SHA256.HashData("abc"u8)));
        Assert.False((await VerifiedFileRename.ExecuteAsync(request, default)).Success);
        Assert.False(File.Exists(other));
        var plan = await VerifiedFileRename.PrepareAsync([[from, to]], default);
        File.WriteAllText(from, "xyz");
        Assert.False((await VerifiedFileRename.ExecuteAsync(plan[0].Request, default)).Success);
        Assert.False(File.Exists(to));
        File.WriteAllText(from, "abc");
        var result = await VerifiedFileRename.ExecuteAsync(plan[0].Request, default);
        Assert.True(result.Success, result.Text);
        Assert.False(File.Exists(from));
        Assert.Equal("abc", File.ReadAllText(to));
    }

    [Fact]
    public void MissingOrInaccessibleSourceCannotRecycleAnExistingDestination()
    {
        var path = At("destination");
        File.WriteAllText(path, "original");
        var target = FileTarget.Prepare(path, true, false);
        Assert.ThrowsAny<IOException>(() => target.CopyFrom(At("absent"), File.Delete, default));
        using var locked = File.Open(At("locked"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Assert.ThrowsAny<IOException>(() => target.CopyFrom(locked.Name, File.Delete, default));
        Assert.Equal("original", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnexpectedTargetIsNeverReplaced(bool overwrite)
    {
        var path = At("destination");
        var target = FileTarget.Prepare(path, overwrite, false);
        File.WriteAllText(path, "created late");
        Assert.ThrowsAny<IOException>(() => target.Write("new", File.Delete, default));
        Assert.Equal("created late", File.ReadAllText(path));
    }

    [Fact]
    public void SubstitutedFileWithSameLengthAndTimeRequiresNewApproval()
    {
        var path = At("destination");
        File.WriteAllText(path, "old");
        var target = FileTarget.Prepare(path, true, false);
        File.Move(path, At("old"));
        File.WriteAllText(path, "alt");
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(At("old")));
        Assert.ThrowsAny<IOException>(() => target.Write("new", File.Delete, default));
        Assert.Equal("alt", File.ReadAllText(path));
    }

    [Fact]
    public void FailedCommitRestoresTheOldFileBeforeRecycling()
    {
        var path = At("destination");
        File.WriteAllText(path, "old");
        var target = FileTarget.Prepare(path, true, false);
        Assert.ThrowsAny<IOException>(() => target.Commit(() => throw new IOException(), File.Delete, default));
        Assert.Equal("old", File.ReadAllText(path));
        string? previous = null;
        target.Write("replaced", backup =>
        {
            Assert.Equal("replaced", File.ReadAllText(path));
            previous = File.ReadAllText(backup);
            File.Delete(backup);
        }, default);
        Assert.Equal("old", previous);
    }

    [Fact]
    public void ACopyPreservesInternetOriginAndLastWriteTime()
    {
        var from = At("source.txt");
        var to = At("copy.txt");
        File.WriteAllText(from, "text");
        const string origin = "[ZoneTransfer]\r\nZoneId=3\r\n";
        File.WriteAllText(from + ":Zone.Identifier", origin);
        File.SetLastWriteTimeUtc(from, DateTime.UtcNow.AddDays(-5));
        FileTarget.Prepare(to, false, false).CopyFrom(from, File.Delete, default);
        Assert.Equal(origin, File.ReadAllText(to + ":Zone.Identifier"));
        Assert.Equal(File.GetLastWriteTimeUtc(from), File.GetLastWriteTimeUtc(to));
    }

    [Fact]
    public void CopyTreePreservesContentsAndHonorsCancellation()
    {
        var source = _temp.CreateSubdirectory("source");
        var child = source.CreateSubdirectory("child");
        File.WriteAllText(Path.Combine(child.FullName,"doc"), "text");
        var path = At("dest");
        var target = FileTarget.Prepare(path, false, true);
        Assert.ThrowsAny<OperationCanceledException>(() => target.CopyFrom(source.FullName, File.Delete, new(true)));
        Assert.False(Directory.Exists(path));
        target.CopyFrom(source.FullName, File.Delete, default);
        Assert.Equal("text", File.ReadAllText(Path.Combine(path, "child", "doc")));
        Assert.ThrowsAny<IOException>(() => FileTarget.CheckSeparation(source.FullName, Path.Combine(child.FullName, "sub")));
        Assert.ThrowsAny<IOException>(() => FileTarget.CheckSeparation(child.FullName, source.FullName));
    }
}

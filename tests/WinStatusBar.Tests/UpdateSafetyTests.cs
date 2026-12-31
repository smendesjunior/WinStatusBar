using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using WinStatusBar.Core.Integration;
using WinStatusBar.Services;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class UpdateSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "WinStatusBar.Tests", Guid.NewGuid().ToString("N"));
    private string Updates => Path.Combine(_root, "Updates");
    private string Cache => Path.Combine(Updates, UpdateRules.SetupFileName);
    private string Attempts => Path.Combine(Updates, UpdateRules.InstallAttemptsFileName);
    private string Source => Path.Combine(_root, "source");
    private const string Build = "20261110000000";
    private readonly List<ProcessStartInfo> _launches = [];
    private readonly UpdateRun _run;
    private Func<Task<bool>> _busy = () => Task.FromResult(false);

    public UpdateSafetyTests()
    {
        Directory.CreateDirectory(Source);
        Directory.CreateDirectory(Updates);
        File.WriteAllText(Path.Combine(_root, "update-source.json"), JsonSerializer.Serialize(new { Mode = "Local", LocalDirectory = Source }));
        File.WriteAllText(Path.Combine(Source, UpdateRules.SetupFileName), "synthetic");
        Manifest(Build);
        _run = new UpdateRun("20261109000000", _root, () => _busy(), start => { _launches.Add(start); return Task.FromResult(0); });
    }

    private void Manifest(string build)
    {
        var manifest = new UpdateManifest("1.0.0", build, Convert.ToHexString(SHA256.HashData("synthetic"u8)), 9, null);
        File.WriteAllText(Path.Combine(Source, UpdateRules.ManifestFileName), JsonSerializer.Serialize(manifest));
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("2026")]
    [InlineData("20260230000000")]
    [InlineData("2026110900000a")]
    public async Task MalformedBuildNeverClearsEvidence(string build)
    {
        Manifest(build);
        File.WriteAllText(Attempts, "before");
        File.WriteAllText(Cache, "cached");
        Assert.Equal(UpdateStage.Failed, (await AppUpdater.RunAsync(false, _run)).Stage);
        Assert.Equal("before", File.ReadAllText(Attempts));
        Assert.Equal("cached", File.ReadAllText(Cache));
        Assert.Empty(_launches);
    }

    [Fact]
    public async Task BrokenLedgerBlocksAutomaticRunButManualCanRepairIt()
    {
        File.WriteAllText(Attempts, "{\"Count\":2,");
        Assert.Equal(UpdateStage.Failed, (await AppUpdater.RunAsync(false, _run)).Stage);
        Assert.Empty(_launches);
        Assert.Equal(UpdateStage.Installing, (await AppUpdater.RunAsync(true, _run)).Stage);
        Assert.Contains("/allowbusy", Assert.Single(_launches).ArgumentList);
        Assert.Equal(1, UpdateRules.LoadInstallAttempts(Attempts)?.Count);
    }

    [Fact]
    public async Task LockedLedgerCannotBeReplacedOrIgnoredByAutomaticRun()
    {
        UpdateRules.SaveInstallAttempts(Attempts, new(Build, 1, DateTimeOffset.UtcNow));
        using (File.Open(Attempts, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(UpdateStage.Failed, (await AppUpdater.RunAsync(false, _run)).Stage);
            Assert.Empty(_launches);
            Assert.Equal(1, UpdateRules.LoadInstallAttempts(Attempts)?.Count);
        }
        Assert.Empty(Directory.GetFiles(Updates, "*.tmp"));
        Assert.Equal(UpdateStage.Installing, (await AppUpdater.RunAsync(false, _run)).Stage);
        Assert.Single(_launches);
        Assert.Equal(2, UpdateRules.LoadInstallAttempts(Attempts)?.Count);
    }

    [Fact]
    public async Task GatewayRequestDefersEvenWithIdleBarAndReleasedLeaseAllowsInstall()
    {
        using (InstallationActivity.EnterRequest(_root))
        {
            Assert.Equal(UpdateStage.Failed, (await AppUpdater.RunAsync(false, _run)).Stage);
            Assert.Empty(_launches);
            Assert.False(File.Exists(Attempts));
        }
        Assert.Equal(UpdateStage.Installing, (await AppUpdater.RunAsync(false, _run)).Stage);
        Assert.DoesNotContain("/allowbusy", Assert.Single(_launches).ArgumentList);
    }

    [Fact]
    public void DrainingLeasesAreSharedByBarAndSetupAndRejectNewRequests()
    {
        using (InstallationActivity.Drain(_root))
        using (InstallationActivity.Drain(_root))
            Assert.Throws<IOException>(() => InstallationActivity.EnterRequest(_root));
        using var active = InstallationActivity.EnterRequest(_root);
        Assert.Throws<IOException>(() => InstallationActivity.Drain(_root));
    }

    [Fact]
    public async Task UnknownActivityDefersButTwoHourLimitStillApplies()
    {
        _busy = () => throw new InvalidOperationException("dispatcher unavailable");
        Assert.Equal(UpdateStage.Failed, (await AppUpdater.RunAsync(false, _run)).Stage);
        Assert.Empty(_launches);
        _run.DeferredSince = DateTimeOffset.UtcNow.AddHours(-2);
        Assert.Equal(UpdateStage.Installing, (await AppUpdater.RunAsync(false, _run)).Stage);
        Assert.Contains("/allowbusy", Assert.Single(_launches).ArgumentList);
    }

    [Fact]
    public async Task BusyRechecksNeedNoReadAndLaunchRevalidatesEvenWithIdenticalMetadata()
    {
        _busy = () => Task.FromResult(true);
        await AppUpdater.RunAsync(false, _run);
        Assert.Equal("synthetic", File.ReadAllText(Cache));
        DateTime stamp = File.GetLastWriteTimeUtc(Cache);
        File.Delete(Path.Combine(Source, UpdateRules.SetupFileName));
        using (File.Open(Cache, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            for (int i = 0; i < 120; i++)
            {
                var progress = await AppUpdater.RunAsync(false, _run);
                Assert.Contains("já foi baixada", progress.Text);
            }
        }
        Assert.Empty(_launches);
        File.WriteAllText(Cache, "changed!!");
        File.SetLastWriteTimeUtc(Cache, stamp);
        _busy = () => Task.FromResult(false);
        Assert.Equal(UpdateStage.Failed, (await AppUpdater.RunAsync(false, _run)).Stage);
        Assert.Empty(_launches);
        Assert.False(File.Exists(Attempts));
    }

    [Fact]
    public async Task ChangedFingerprintForcesRecheckWhileDeferred()
    {
        _busy = () => Task.FromResult(true);
        await AppUpdater.RunAsync(false, _run);
        File.WriteAllText(Cache, "tampered");
        await AppUpdater.RunAsync(false, _run);
        Assert.Equal("synthetic", File.ReadAllText(Cache));
        Assert.Empty(_launches);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StalledReadOrWriteTimesOutEvenIfStreamIgnoresCancellation(bool write)
    {
        using var source = write ? new MemoryStream([1]) : new StalledStream();
        using var target = write ? new StalledStream() : new MemoryStream();
        using var stall = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AppUpdater.CopyWithProgressAsync(source, target, 1, "Synthetic", stall, TimeSpan.FromMilliseconds(50)).WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(stall.IsCancellationRequested);
        Assert.Equal(UpdateStage.Installing, (await AppUpdater.RunAsync(false, _run)).Stage);
    }

    [Fact]
    public async Task AnUnresponsiveFileOpenReleasesTheNextCheck()
    {
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                AppUpdater.WithDeadlineAsync(TimeSpan.FromMilliseconds(50), _ => ready.Task).WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal(UpdateStage.Installing, (await AppUpdater.RunAsync(false, _run)).Stage);
        }
        finally { ready.SetResult(true); }
    }

    private sealed class StalledStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => new(new TaskCompletionSource<int>().Task);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            => new(new TaskCompletionSource().Task);
    }
}

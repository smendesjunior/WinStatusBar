using System.Text.Json;
using WinStatusBar.Core.Metrics;
using WinStatusBar.Core.Settings;
using Xunit;

namespace WinStatusBar.Tests;

public class SystemConnectionsTests
{
    [Fact] public async Task HotspotSourceIsCapturedAndFailureAfterStoppingIsPartial()
    {
        string target = "chosen", started = "";
        bool on = true;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = HotspotSourceChange.SwitchAsync("old", target, _ => on,
            async _ => { await stopped.Task; on = false; return null; },
            profile => { started = profile; return Task.FromResult<string?>("Negado"); });
        target = "other";
        stopped.SetResult();
        var result = await pending;
        Assert.Equal("chosen", started);
        Assert.Contains("interrompido", result.Error);
        Assert.Contains("Negado", result.Error);
        Assert.False(on);
    }

    [Fact] public async Task NoRestartIfStopWasNotConfirmed()
    {
        int calls = 0;
        var result = await HotspotSourceChange.SwitchAsync("old", "new", _ => true,
            _ => Task.FromResult<string?>(null),
            _ => { calls++; return Task.FromResult<string?>(null); });
        Assert.Equal(0, calls);
        Assert.NotNull(result.Error);
        Assert.Equal("old", result.Source);
    }

    [Fact] public async Task HotspotTimeoutOwnershipDoesNotTravelWithPreferences()
    {
        string json = JsonSerializer.Serialize(JsonSerializer.Deserialize<AppSettings>("""{"RestoreHotspotIdleTimeout":true}"""));
        Assert.DoesNotContain("RestoreHotspotIdleTimeout", json);
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "timeout");
            var a = new HotspotTimeoutJournal(path, "machine-A/user");
            var b = new HotspotTimeoutJournal(path, "machine-B/user");
            bool enabled = true;
            Task Set(bool next) { enabled = next; return Task.CompletedTask; }
            await a.ApplyAsync(true, () => enabled, Set);
            Assert.False(enabled);
            await b.ApplyAsync(false, () => enabled, Set);
            Assert.False(enabled);
            await a.ApplyAsync(false, () => enabled, Set);
            Assert.True(enabled);
            Assert.False(File.Exists(path));
            enabled = false; // Already off by user when the keeper is enabled.
            await a.ApplyAsync(true, () => enabled, Set);
            await a.ApplyAsync(false, () => enabled, Set);
            Assert.False(enabled);
        }
        finally { dir.Delete(true); }
    }

    [Fact] public async Task HotspotTimeoutRequiresDurableOwnershipBeforeChangingWindows()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var journal = new HotspotTimeoutJournal(dir.FullName, "owner");
            int writes = 0;
            await Assert.ThrowsAnyAsync<Exception>(() => journal.ApplyAsync(true, () => true, enabled => { writes++; return Task.CompletedTask; }));
            Assert.Equal(0, writes);
        }
        finally { dir.Delete(true); }
    }

    [Fact] public async Task WifiWaitsForScanCompletionAndLabelsTheCacheOnTimeout()
    {
        var complete = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool read = false;
        var request = WifiNetworks.ReadAfterScanAsync([complete.Task], () => { read = true; return []; },
            TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.False(read);
        complete.SetResult(true);
        Assert.True((await request).Fresh);
        Assert.True(read);
        var never = new TaskCompletionSource<bool>();
        Assert.False((await WifiNetworks.ReadAfterScanAsync([never.Task], () => [], TimeSpan.Zero, default)).Fresh);
        Assert.False((await WifiNetworks.ReadAfterScanAsync([Task.FromResult(false)], () => [], TimeSpan.Zero, default)).Fresh);
    }

    [Fact] public void WifiRequiresTheRequestedAdapterProfileAndSecurity()
    {
        var wanted = new WifiNetwork(Guid.NewGuid(), "office", [1, 2], "saved", 70, false, true, 7, 4, true);
        var connected = wanted with { Connected = true };
        Assert.True(WifiNetworks.MatchesConnection(wanted, connected));
        Assert.False(WifiNetworks.MatchesConnection(wanted, connected with { Adapter = Guid.NewGuid() }));
        Assert.False(WifiNetworks.MatchesConnection(wanted, connected with { Auth = 4 }));
        Assert.False(WifiNetworks.MatchesConnection(wanted, connected with { Cipher = 2 }));
        Assert.False(WifiNetworks.MatchesConnection(wanted, connected with { Profile = "other" }));
        Assert.False(WifiNetworks.MatchesConnection(wanted, connected with { Secure = false }));
        Assert.False(WifiNetworks.MatchesConnection(wanted, wanted));
    }

    [Fact] public void BluetoothWaitsForActualPairingResultAcrossFlyouts()
    {
        var request = new BluetoothPairing();
        Assert.True(request.TryStart("first"));
        Assert.False(request.TryStart("first"));
        Assert.False(request.TryStart("other"));
        request.Finish("old", "stale");
        Assert.Equal("first", request.Active);
        request.Finish("first", "done");
        Assert.Null(request.Active);
        Assert.True(request.TryStart("other"));
    }

    [Fact] public void BluetoothNamesDistinguishHomonymsAndUnknownConnections()
    {
        string id = "Bluetooth#AA:BB:CC:DD:EE:FF";
        string label = BluetoothPairing.Label("", id);
        Assert.NotEmpty(label);
        Assert.DoesNotContain("AA:BB", label);
        Assert.NotEqual(BluetoothPairing.Label("buds", "id-1"), BluetoothPairing.Label("buds", "id-2"));
        Assert.Contains("não informada", BluetoothPairing.Description(null, true, false));
        Assert.Contains("não conectado", BluetoothPairing.Description(false, true, false));
    }
}

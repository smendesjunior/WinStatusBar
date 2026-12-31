using System.Text.Json.Nodes;
using WinStatusBar.Core.Ai;
using Xunit;

namespace WinStatusBar.Tests;

public class AccountSessionTests
{
    [Fact]
    public async Task LoginWaitsForInitializationAndOwnsNavigation()
    {
        var gate = new QuotaBrowserGate();
        var initializing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool ready = false;
        int builds = 0;
        List<string> navigations = [];
        async Task Ensure()
        {
            if (ready) return;
            builds++;
            await initializing.Task;
            ready = true;
        }

        var reading = gate.RefreshAsync(async token =>
        {
            await Ensure();
            token.ThrowIfCancellationRequested();
            navigations.Add("refresh");
        });
        var signIn = gate.ExclusiveAsync(async () =>
        {
            await Ensure();
            navigations.Add("login");
        });
        Assert.True(gate.ExclusivePending);
        initializing.SetResult();
        await Task.WhenAll(reading, signIn);
        Assert.Equal(1, builds);
        Assert.Equal(["login"], navigations);
        Assert.False(gate.ExclusivePending);
    }

    [Fact]
    public async Task FailedClearDoesNotSignalSuccessAndReleasesTheBrowser()
    {
        var gate = new QuotaBrowserGate();
        bool cached = true, readAgain = false;
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = gate.RefreshAsync(async ct =>
        {
            await late.Task;
            ct.ThrowIfCancellationRequested();
            cached = false;
        });
        var clear = gate.ExclusiveAsync(async () =>
        {
            await Task.FromException(new IOException());
            cached = false;
        });
        late.SetResult();
        await refresh;
        await Assert.ThrowsAsync<IOException>(() => clear);
        Assert.True(cached);
        Assert.False(gate.ExclusivePending);
        await gate.RefreshAsync(_ => { readAgain = true; return Task.CompletedTask; });
        Assert.True(readAgain);
    }

    private static JsonObject Factory()
    {
        var general = new JsonArray();
        foreach (var (key, value) in QiraSettingsGuard.FactoryGeneral) general.Add(new JsonObject { ["Key"] = key, ["Value"] = value });
        return new JsonObject { ["generalData"] = general, ["other"] = new JsonArray("original") };
    }

    [Fact]
    public void QiraNeverOverwritesUnknownPreferencesOrRemembersPartialData()
    {
        var current = Factory();
        current["generalData"]!.AsArray().Add(new JsonObject { ["Key"] = "unknown", ["Value"] = "v" });
        var mine = current.DeepClone().AsObject();
        mine["generalData"]![0]!["Value"] = "pt-BR";
        Assert.Equal(QiraSettingsGuard.Action.Restore, QiraSettingsGuard.Decide(current, mine));
        current["generalData"]!.AsArray().Last()!["Value"] = "edited";
        Assert.Equal(QiraSettingsGuard.Action.None, QiraSettingsGuard.Decide(current, mine));
        current.Remove("generalData");
        Assert.Equal(QiraSettingsGuard.Action.None, QiraSettingsGuard.Decide(current, mine));
    }

    [Fact]
    public async Task QiraRequiresUnchangedOtherGroupsAndConfirmedReadback()
    {
        var mine = Factory();
        mine["generalData"]![0]!["Value"] = "pt-BR";
        var edited = Factory();
        edited["other"] = new JsonArray("different");
        Assert.NotEqual(QiraSettingsGuard.Action.Restore, QiraSettingsGuard.Decide(edited, mine));
        int writes = 0;
        Task<bool> Write(string _) { writes++; return Task.FromResult(true); }
        Assert.False(await QiraSettingsGuard.TryRestoreAsync(Factory(), mine, false, Write, () => Task.FromResult<JsonObject?>(mine)));
        Assert.False(await QiraSettingsGuard.TryRestoreAsync(edited, mine, true, Write, () => Task.FromResult<JsonObject?>(mine)));
        Assert.Equal(0, writes);
        Assert.False(await QiraSettingsGuard.TryRestoreAsync(Factory(), mine, true, _ => Task.FromResult(false), () => throw new Exception("HTTP 500")));
        Assert.False(await QiraSettingsGuard.TryRestoreAsync(Factory(), mine, true, Write, () => Task.FromResult<JsonObject?>(Factory())));
        Assert.True(await QiraSettingsGuard.TryRestoreAsync(Factory(), mine, true, Write, () => Task.FromResult<JsonObject?>(mine)));
        Assert.Equal(2, writes);
    }
}

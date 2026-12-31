using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Local;
using Xunit;

namespace WinStatusBar.Tests;

public class GatewayLocalAiTests
{
    private static readonly ProcInfo Ollama = new(1, 0, "ollama"), Lm = new(2, 0, "lms"),
        Runner = new(3, 1, "llama-server"), Word = new(4, 0, "WINWORD");
    private static readonly TcpConn[] Tcp =
    [
        new(3, 23000, 0, true, false, true), new(1, 11434, 0, true, false, true),
        new(2, 1234, 0, true, false, true),
        new(4, 50100, 11434, false, true, true), new(1, 11434, 50100, false, true, true)
    ];

    [Fact]
    public void ActiveLmWinsAndSwitchClearsOllamaMetadata()
    {
        using var provider = new LocalAiProvider();
        var now = DateTime.UtcNow;
        void Poll(ProcInfo[] procs, uint active, int step) => provider.PollSnapshot(procs, now.AddSeconds(step),
            pids => pids.Contains(active) ? 60 : 0, pid => (pid, 0), pid => $"{pid}.exe",
            () => Tcp, port => { Assert.Equal(11434, port); return ("modelo", 1); });
        Poll([Ollama, Runner, Lm, Word], 3, 1);
        Assert.Equal("Ollama", provider.ServerDisplay);
        Assert.Equal("modelo", provider.Sessions.Single().Model);
        Assert.Equal(["Word"], provider.LastClients);
        Poll([Ollama, Runner, Lm, Word], 2, 2);
        Assert.Equal("LM Studio", provider.ServerDisplay);
        Assert.Null(provider.Sessions.Single().Model);
        Assert.Equal("2.exe", provider.ServerImagePath);
        Assert.Empty(provider.LastClients);
        Assert.Equal(AgentState.Running, provider.Sessions.Single().State);
        Poll([], 0, 3);
        Assert.Null(provider.ServerDisplay);
        Assert.Null(provider.ServerImagePath);
        Assert.Null(provider.LastGpu);
        Assert.Null(provider.LastCpuCores);
        Assert.Empty(provider.LastClients);
        Assert.Empty(provider.Sessions);
    }

    [Fact]
    public void PidReuseDropsPreviousCpuAndHysteresisAndRequeriesModel()
    {
        using var provider = new LocalAiProvider();
        var now = DateTime.UtcNow;
        void Poll(int step, ulong created, double cpu, string name) => provider.PollSnapshot([Ollama], now.AddSeconds(step),
            _ => 0, _ => (created, cpu), _ => null, () => Tcp, _ => (name, 1));
        Poll(1, 50, 1, "A");
        Poll(2, 50, 5, "A");
        var previous = Assert.Single(provider.Sessions);
        Assert.Equal(AgentState.Running, previous.State);
        Poll(3, 99, 30, "B");
        var current = Assert.Single(provider.Sessions);
        Assert.NotEqual(previous.Id, current.Id);
        Assert.NotEqual(AgentState.Running, current.State);
        Assert.Equal("B", current.Model);
        Assert.Equal(0, provider.LastCpuCores);
    }
}

using WinStatusBar.Core.Ai.Claude;
using WinStatusBar.Core.Integration;
using Xunit;

namespace WinStatusBar.Tests;

[CollectionDefinition("ClaudeConfigDirEnv", DisableParallelization = true)]
public class ClaudeConfigDirEnvCollection { }

/// <summary>Com CLAUDE_CONFIG_DIR (pasta do Claude Code movida para outro disco), tudo deve vir de lá.</summary>
[Collection("ClaudeConfigDirEnv")]
public class ClaudeConfigDirTests
{
    private static void WithConfigDir(string? value, Action body)
    {
        string? before = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", value);
        try { body(); }
        finally { Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", before); }
    }

    [Fact]
    public void StateFileFollowsConfigDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wsb-claude-" + Guid.NewGuid().ToString("N"));
        WithConfigDir(dir, () =>
        {
            Assert.Equal(dir, ClaudeIntegrationInstaller.ClaudeConfigDir());
            Assert.Equal(Path.Combine(dir, ".claude.json"), ClaudeIntegrationInstaller.ClaudeStateFile());
        });
    }

    [Fact]
    public void StateFileDefaultsToUserProfile()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        WithConfigDir(null, () =>
        {
            Assert.Equal(Path.Combine(home, ".claude"), ClaudeIntegrationInstaller.ClaudeConfigDir());
            Assert.Equal(Path.Combine(home, ".claude.json"), ClaudeIntegrationInstaller.ClaudeStateFile());
        });
    }

    [Fact]
    public void BootstrapReadsProjectsUnderConfigDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wsb-claude-" + Guid.NewGuid().ToString("N"));
        string project = Path.Combine(dir, "projects", "C--proj");
        Directory.CreateDirectory(project);
        string transcript = Path.Combine(project, "11111111-2222-3333-4444-555555555555.jsonl");
        File.WriteAllText(transcript,
            "{\"type\":\"user\",\"sessionId\":\"11111111-2222-3333-4444-555555555555\",\"cwd\":\"C:\\\\proj\",\"message\":{\"role\":\"user\",\"content\":\"oi\"}}\n");
        try
        {
            WithConfigDir(dir, () =>
            {
                var provider = new ClaudeCodeProvider();
                Assert.Equal(1, provider.Bootstrap(TimeSpan.FromMinutes(10)));
            });
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

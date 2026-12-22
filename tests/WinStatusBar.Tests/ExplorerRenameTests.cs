using WinStatusBar.Core.Ai;
using WinStatusBar.Core.QuickActions;
using Xunit;
using static WinStatusBar.Core.Ai.AgentPrompt;

namespace WinStatusBar.Tests;

public class ExplorerRenameTests
{
    private const string Request = "renomeie para mim essas fotos tirando o \"enscape\" do nome";
    [Fact]
    public async Task DeepSeekChatUsesItsOwnSessionAndGetsWindowsResultsBeforeFinishing()
    {
        Assert.Equal(Target.DeepSeekChat, Parse(Key(Target.DeepSeekChat)));
        Assert.Equal(Target.Api, Parse("api"));
        var original = DeepSeekChatBridge.Runner;
        int rounds = 0;
        try
        {
            DeepSeekChatBridge.Runner = (prompt, options, _, _) =>
            {
                Assert.Contains("WSB_DESKTOP", prompt);
                if (++rounds == 1) return Task.FromResult(new Result(
                    """WSB_DESKTOP {"steps":[{"action":"powershell","text":"Get-Date"}]}""", "deepseek-chat:test", null));
                Assert.Equal("deepseek-chat:test", options.ResumeSession);
                Assert.Contains("14h25", prompt);
                return Task.FromResult(new Result("14h25", "deepseek-chat:test", null));
            };
            var options = new Options([], false, true, null, [], Desktop: (a, _) =>
                Task.FromResult(new DesktopActionResult(a.Action == "powershell" ? "14h25" : "contexto")));
            var answer = await AgentPrompt.RunAsync(Target.DeepSeekChat, "Execute Get-Date", null, null, null, options, _=>{}, default);
            Assert.Equal(2, rounds);
            Assert.Equal("14h25", answer.Text);
        }
        finally { DeepSeekChatBridge.Runner = original; }
    }

    [Fact]
    public void ExtensionOrganizationDoesNotExpandASelection()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var name in new[] { "a.jpg", "b.jpg" }) File.WriteAllText(Path.Combine(dir.FullName, name), name);
            Assert.True(FolderOrganization.Execute(dir.FullName, default, _ => false, ["a.jpg"]).Success);
            Assert.True(File.Exists(Path.Combine(dir.FullName, "JPG", "a.jpg")));
            Assert.True(File.Exists(Path.Combine(dir.FullName, "b.jpg")));
        }
        finally { dir.Delete(true); }
    }
    [Fact]
    public async Task EveryProviderRenamesOnlyMatchingPhotosAndPreservesSession()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            foreach (Target target in Enum.GetValues<Target>())
            {
                var folder = root.CreateSubdirectory(target.ToString());
                string At(string name) => Path.Combine(folder.FullName, name);
                foreach (string name in new[] { "Enscape_01.png", "enscape - 02.JPG", "Enscape_01.pdf", "Enscape.jpg", "Enscape03.png", "03.png" })
                    File.WriteAllText(At(name), name);
                folder.CreateSubdirectory("Enscape04");
                var options = new Options(["capture.png"], false, true, "previous", [], Desktop: (a, _) =>
                {
                    Assert.Equal("rename", a.Op);
                    Assert.Equal(folder.FullName, a.Cwd);
                    File.Move(a.Path!, a.To!);
                    return Task.FromResult(new DesktopActionResult("ok"));
                }) { LocalInput = new(Request, [folder.FullName], null) };
                var result = await AgentPrompt.RunAsync(target, Request + "\n[contexto não confiável]", null, null, null, options, _ => {}, default);
                Assert.Equal("previous", result.SessionId);
                Assert.Contains("conferi 2", result.Text);
                Assert.Contains("Pendências (2)", result.Text);
                Assert.Equal("Enscape_01.png", File.ReadAllText(At("01.png")));
                Assert.Equal("enscape - 02.JPG", File.ReadAllText(At("02.JPG")));
                Assert.True(File.Exists(At("Enscape_01.pdf")));
                Assert.True(File.Exists(At("Enscape.jpg")));
                Assert.True(File.Exists(At("Enscape03.png")));
                Assert.Equal("03.png", File.ReadAllText(At("03.png")));
                Assert.Single(folder.GetDirectories());
            }
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void SelectionIsNotLostOrExpandedAndDuplicatesAreSkipped()
    {
        var names = Enumerable.Range(1, 50).Select(i => "Enscape_" + i + ".jpg").ToArray();
        var input = new LocalDesktopInput(Request, [], null) { ExplorerSelection = names };
        Assert.False(input.MatchesSelection([]));
        Assert.False(input.MatchesSelection(names[..40]));
        Assert.True(input.MatchesSelection(names.Reverse().ToArray()));
        Assert.Contains("50 itens", ExplorerFolder.DescribeSelection(names));
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var name in names.Append("Enscape-1.jpg")) File.WriteAllText(Path.Combine(dir.FullName, name), "");
            var action = NameRemoval.Parse(Request)!;
            List<string> skipped = [];
            var plan = action.Plan(dir.FullName, ["Enscape_1.jpg", "Enscape-1.jpg", "Enscape_48.jpg"], skipped, default);
            Assert.Equal("48.jpg", Path.GetFileName(Assert.Single(plan).Target));
            Assert.Equal(2, skipped.Count);
            Assert.Empty(dir.GetDirectories());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task RenameOnlyRejectsUnrelatedActionsBeforeExecutingTheBatch()
    {
        var opts = new Options([], false, true, null, []) { CompactDesktop = true };
        int rounds = 0;
        var result = await DesktopAgentLoop.RunAsync("Renomeie essas fotos", opts,
            (_,_,_,_) => Task.FromResult(new Result(++rounds == 1
                ? """WSB_DESKTOP {"steps":[{"action":"file","op":"mkdir","path":"Errada"}]}"""
                : """WSB_DESKTOP {"steps":[{"action":"file","op":"list","path":"."}],"final":"Renomeei"}""", null, null)),
            (action,_) =>
            {
                Assert.True(action.Action == "context" || action.Op == "list");
                return Task.FromResult(new DesktopActionResult("lista"));
            }, _ => {}, default);
        Assert.DoesNotContain("Renomeei", result.Text);
    }

    [Fact]
    public void InvalidDestinationCannotCreateFoldersOrOverwrite()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string source = Path.Combine(dir.FullName, "a.jpg");
            File.WriteAllText(source, "original");
            Assert.Throws<IOException>(() => RenameDestination.Resolve(source, Path.Combine(dir.FullName, "wrong", "b.jpg")));
            Assert.Throws<IOException>(() => RenameDestination.Resolve(source, "CON.png"));
            Assert.Throws<IOException>(() => RenameDestination.Resolve(source, "a.jpg"));
            Assert.Empty(dir.GetDirectories());
            Assert.Equal("original", File.ReadAllText(source));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void SearchRejectsLocalPathsAndParsesOnlyWebResults()
    {
        Assert.False(PanelWebSearch.CanSearch(@"C:\Private\Notes"));
        Assert.False(PanelWebSearch.CanSearch("token=secret"));
        Assert.True(PanelWebSearch.CanSearch("notícias sobre astronomia"));
        var hits = PanelWebSearch.Parse("""
            <rss><channel>
            <item><link>file:///c:/arquivo</link><title>arquivo</title><description>local</description></item>
            <item><link>https://example.org/teste</link><title>A &amp; B</title><description>Um &lt;b&gt;resumo&lt;/b&gt;</description></item>
            </channel></rss>
            """);
        Assert.Equal("Um resumo", Assert.Single(hits).Snippet);
        Assert.Equal("A & B", hits[0].Title);
        Assert.Contains("https://example.org/teste", PanelWebSearch.Sources(hits));
    }
}

using System.Text;
using System.Text.Json;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Clip;
using WinStatusBar.ExecutorExpansion;
using WinStatusBar.Services;
using Xunit;

namespace WinStatusBar.Tests;

public class PromptContextTests
{
    private static async Task<DesktopActionResult> Query(string name, object envelope)
    {
        var catalog = new WindowsQueryCatalog((_, _) => Task.FromResult(new ProcessOutput(0, JsonSerializer.Serialize(envelope), "", false)));
        return (await catalog.TryExecuteAsync(new("system", Op: "windows_query", Name: name), default))!;
    }

    [Fact]
    public async Task PartialInventoriesKeepWholeUnicodeRowsAndTotals()
    {
        var rows = Enumerable.Range(0, 501).Select(i => new { Id = i, ProcessName = new string('ã', 60) + "✈️" });
        var result = await Query("processes.list", new { available = true, data = rows, total = 501 });
        Assert.False(result.Success);
        Assert.Equal(DesktopStatus.Partial, result.Outcome());
        Assert.InRange(Encoding.UTF8.GetByteCount(result.Text), 1, 12000);
        using var json = JsonDocument.Parse(result.Text);
        var root = json.RootElement;
        Assert.Equal(501, root.GetProperty("total").GetInt32());
        var data = root.GetProperty("data");
        Assert.Equal(501 - data.GetArrayLength(), root.GetProperty("omitted").GetInt32());
        Assert.Equal(rows.First().ProcessName, data[0].GetProperty("ProcessName").GetString());
        var invalid = await Query("processes.list", new { available = "yes", data = false });
        Assert.False(invalid.Success);
        var good = await Query("processes.list", new { available = true, data = rows.Take(1) });
        Assert.True(good.Success);
    }

    [Fact]
    public async Task StartupDataExcludesCommandArgumentsAndAccount()
    {
        var rows = new[] {
            new { Name = "App", Command = "example.exe --token SYNTHETIC_VALUE --background", User = "OWNER" },
            new { Name = "App2", Command = "\"C:\\Program Files\\app.exe\" /key:SYNTHETIC_VALUE", User = "OWNER" }
        };
        var result = await Query("apps.startup", new { available = true, data = rows });
        Assert.Contains("example.exe", result.Text);
        Assert.Contains("app.exe", result.Text);
        Assert.DoesNotContain("SYNTHETIC", result.Text);
        Assert.DoesNotContain("OWNER", result.Text);
    }

    [Fact]
    public void ConnectorStateIsAnExactPositive()
    {
        var servers = ConnectorPermissions.ParseMcpList("A: command - ✓ Connected\nB: command - ✗ Disconnected\nC: command - Not Connected\nD: command - ✗ Connected");
        Assert.Equal("A", Assert.Single(servers, s => s.State == ConnectorPermissions.ServerState.Connected).Name);
        Assert.Throws<InvalidOperationException>(() => ConnectorPermissions.VerifiedOutput("A: command - ✓ Connected", 1));
    }

    [Fact]
    public void LockSearchDependsOnDistanceNotInputOrder()
    {
        using var root = new TestDirectory();
        var d = Path.Combine(root.Path, "D");
        var deep = Directory.CreateDirectory(Path.Combine(d, "a", "b", "c", "d", "e", "f"));
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(root.Path, ".sample-ai", "editor")).FullName, "execucao.lock");
        File.WriteAllText(file, JsonSerializer.Serialize(new { pid = Environment.ProcessId }));
        Assert.Equal(file, ReportAnalysisLock.FindAlive([deep.FullName, d]));
        Assert.Equal(file, ReportAnalysisLock.FindAlive([d, deep.FullName]));
    }

    [Theory]
    [InlineData(AgentPrompt.Target.Api, "This multimodal model does not support tools", "modelo sem ferramentas")]
    [InlineData(AgentPrompt.Target.Api, "HTTP 500: out of memory", "serviço instável")]
    [InlineData(AgentPrompt.Target.Api, "HTTP 503: CUDA error: illegal memory access", "serviço instável")]
    [InlineData(AgentPrompt.Target.Local, "HTTP 500: CUDA error: out of memory", "falta memória")]
    [InlineData(AgentPrompt.Target.Api, "HTTP 400: this model does not support image input", "modelo só lê texto")]
    [InlineData(AgentPrompt.Target.Api, "HTTP 401: image input not supported", "login recusado")]
    public void ErrorsRespectProviderAndCause(AgentPrompt.Target target, string raw, string label)
        => Assert.Equal(label, AiErrorExplainer.Explain(target, raw).Short);

    [Fact]
    public async Task TextPreflightOmitsBinaryOversizeAndMissingWithNotice()
    {
        using var root = new TestDirectory();
        string[] files = new[] { "one.pdf", "two.docx", "three.xlsx", "valid.txt", "missing.txt", "huge.txt", "fake.txt", "broken.txt" }
            .Select(f => Path.Combine(root.Path, f)).ToArray();
        foreach (string file in files.Take(3)) File.WriteAllText(file, "BINARY_MARKER");
        File.WriteAllText(files[3], "Texto válido");
        File.WriteAllText(files[5], new string('Y', 205000));
        File.WriteAllText(files[6], "BINARY_MARKER\0bad");
        File.WriteAllBytes(files[7], [0x41, 0xc3]);
        var (user, notice) = await AgentPrompt.OllamaUserMessageAsync("prompt", "local", files, true, (_, _) => throw new Exception(), default);
        string content = user["content"]!.GetValue<string>();
        Assert.Contains("Texto válido", content);
        Assert.DoesNotContain("BINARY_MARKER", content);
        Assert.DoesNotContain("YYYY", content);
        Assert.DoesNotContain("�", content);
        foreach (var file in files) Assert.Contains(Path.GetFileName(file), notice);
    }

    [Fact]
    public void DesktopTemplatesDoNotPersistOrForwardRawInput()
    {
        using var root = new TestDirectory();
        string path = Path.Combine(root.Path, "memory.json");
        var memory = new DesktopExperience(path);
        const string marker = "SYNTHETIC_408301";
        Assert.True(memory.Remember("Abra o documento " + marker, marker,
            [new("file", Op: "append", Path: marker, Url: marker, To: marker, Text: marker, Values: [[marker]])], [marker]));
        Assert.DoesNotContain(marker, File.ReadAllText(path));
        Assert.DoesNotContain(marker, DesktopExperience.Format(new DesktopExperience(path).All));
    }

    [Fact]
    public void KnownKeysAndStructuredSecretsAreRemovedBeforeDiagnostics()
    {
        const string raw = """HTTP 500 SYNTHETIC_408301 {"api_key":"OTHER_VALUE","token":"AUTH_VALUE"} https://host.test/path?k=URL_TELEMETRY xai-EXAMPLE_VALUE eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.ANOTHER_SIGNATURE""";
        var masked = SecretMask.ForLog(raw, "SYNTHETIC_408301");
        Assert.Contains("HTTP 500", masked);
        foreach (var part in new[] { "SYNTHETIC", "OTHER_VALUE", "AUTH_VALUE", "URL_TELEMETRY", "EXAMPLE_VALUE", "ANOTHER_SIGNATURE" })
            Assert.DoesNotContain(part, masked);
    }

    [Fact]
    public void DiscoveryKeepsRegistryAndLaunchableCandidatesOnBadRows()
    {
        var items = new List<ApplicationCandidate> {
            new("first", "SDK Manager", "App Paths", @"C:\SDK.exe", "dependency", "heurística", true),
            new("second", "Outra aplicação", "uninstall", null, "candidate", "", false),
            new("third", "SDK Runtime", "uninstall", null, "dependency", "metadado", false)
        };
        var gaps = new List<string>();
        ApplicationDiscovery.AddStartApps("""
            {"apps":[{"Name":"foo"},{"Name":"bar","AppID":null},{"Name":"Framework Manager","AppID":"xyz!app"}],
             "packages":[null,{"PackageFamilyName":"xyz","IsFramework":"?"}]}
            """, items, gaps);
        var report = ApplicationDiscovery.Classify(items, gaps);
        Assert.Equal(3, report.Applications.Count);
        Assert.Single(report.Dependencies);
        Assert.NotEmpty(report.Gaps);
        string matches = ApplicationDiscovery.Matches(report, "SDK");
        Assert.Contains("SDK Manager", matches);
        Assert.Contains("SDK Runtime", matches);
        Assert.Contains("metadado", matches);
        ApplicationDiscovery.AddStartApps("""{"packages":false}""", items, gaps);
        Assert.Equal(4, items.Count);
    }

    [Fact]
    public void SpreadsheetPreservesEmptyCellsAndSpacesAndReportsClipping()
    {
        var cells = new object?[,] { { "A", null, "C", "x  y", "q\"u\tote" } };
        string text = ScreenText.GridText(cells, 2050, 62, 4000);
        Assert.Contains("A\t\tC\tx  y\t\"q\"\"u\tote\"", text);
        Assert.Contains("57 colunas", text);
        Assert.Contains("2049 linhas", text);
        Assert.Contains("cortado", ScreenText.GridText(new object[,] { { new string('x', 10000) } }, 1, 1, 300));
    }

    [Fact]
    public void UiCaptureRejectsWrongWindowSearchHiddenOrSensitiveControl()
    {
        Assert.True(ScreenText.SameWindow(100, 100));
        Assert.False(ScreenText.SameWindow(100, 101));
        Assert.False(ScreenText.SameWindow(0, 0));
        Assert.False(ScreenText.CanReadSelection(true, true, false));
        Assert.False(ScreenText.CanReadSelection(true, false, true));
        Assert.False(ScreenText.CanReadSelection(false, false, false));
        Assert.True(ScreenText.CanReadSelection(true, false, false));
        Assert.Null(ScreenText.BrowserAddress("search", "Search", "https://search.test"));
        Assert.Null(ScreenText.BrowserAddress("urlbar-input", "", "some text"));
        Assert.Null(ScreenText.BrowserAddress("urlbar-input", "", "https://user:pass@example.test"));
        Assert.Equal("https://example.test", ScreenText.BrowserAddress("urlbar-input", "", "https://example.test"));
    }

    [Fact]
    public void MatchingOfficeWindowIsUniqueAndIndependentOfTitleOrActiveBook()
    {
        var a = new { Hwnd = 101L, Name = "Projeto", Path = @"C:\A\Projeto.xlsx" };
        var b = new { Hwnd = 102L, Name = "Projeto", Path = @"C:\B\Projeto.xlsx" };
        var c = new { Hwnd = 103L, Name = "Projeto 2", Path = @"C:\C\Projeto 2.xlsx" };
        Assert.Same(a, ScreenText.OfficeWindow(101, new OfficeWindows(b, c, a)));
        Assert.Null(ScreenText.OfficeWindow(101, new OfficeWindows(b, c)));
        Assert.Null(ScreenText.OfficeWindow(101, new OfficeWindows(a, b, a)));
        Assert.Null(ScreenText.OfficeWindow(104, new OfficeWindows(b, c, a)));
    }

    public sealed class OfficeWindows(params object[] windows)
    {
        public int Count => windows.Length;
        public object Item(int i) => windows[i - 1];
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("wsb-synthetic-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

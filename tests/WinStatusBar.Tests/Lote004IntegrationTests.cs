using System.Text.Json;
using WinStatusBar.Core.Ai;
using WinStatusBar.ExecutorExpansion;
using WinStatusBar.Services;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class Lote004IntegrationTests
{
    [Fact]
    public void GeminiIdentityMustBeUnambiguousAndFromTheSameReading()
    {
        const string label = "Conta do Google: Teste (a@example.org)";
        var a = GoogleUsageText.Identity([label, label, "support@example.org"]);
        Assert.Equal(("a@example.org", "Teste"), a);
        Assert.Null(GoogleUsageText.Identity([]).Email);
        Assert.Null(GoogleUsageText.Identity(["Contato: Suporte (a@example.org)"]).Email);
        Assert.Null(GoogleUsageText.Identity([label, "Google Account: Another (b@example.org)"]).Email);
        Assert.False(GoogleUsageText.SameAccount(a.Email, null));
        Assert.False(GoogleUsageText.SameAccount(null, null));
        Assert.False(GoogleUsageText.SameAccount(a.Email, "b@example.org"));
        Assert.True(GoogleUsageText.SameAccount(a.Email, "A@example.org"));
    }

    [Fact]
    public async Task NonCooperativePageIsRetiredAndLateResultsAreIgnored()
    {
        var hung = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int abandoned = 0, calls = 0;
        using var cts = new CancellationTokenSource();
        var picker = new WebModePicker("Site", _ => { calls++; return hung.Task; },
            (_, _) => Task.CompletedTask, () => [], _ => { }, abandon: () => abandoned++);
        var work = picker.SelectAsync(["B"], cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work.WaitAsync(TimeSpan.FromSeconds(1)));
        hung.SetResult("[]");
        Assert.True(picker.Uncertain);
        Assert.Equal(1, abandoned);
        Assert.Equal(1, calls);
        var other = new WebModePicker("Site", _ => Task.FromResult("""{"ok":true}"""),
            (_, _) => Task.CompletedTask, () => [], _ => { });
        Assert.True(await other.HasPickerAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelAfterChangingModeOnlyRestoresTheSameDocument(bool navigate)
    {
        string selected = "A";
        bool open = true, current = true;
        int changes = 0;
        using var cts = new CancellationTokenSource();
        Task<string> Script(string script)
        {
            if (script.Contains("getBoundingClientRect"))
                return Task.FromResult(JsonSerializer.Serialize(new { x = script.Contains(")[1]") ? 2 : script.Contains(")[0]") ? 1 : 0, y = 1, w = 42 }));
            if (script.Contains("upsell:")) return Task.FromResult("""{"upsell":false}""");
            if (!open) return Task.FromResult("[]");
            return Task.FromResult(JsonSerializer.Serialize(new[] { "A", "B" }.Select(label => new
                { label, selected = selected == label, disabled = false, role = "option", popup = "", description = "" })));
        }
        Task Dispatch(string method, string json)
        {
            using var doc = JsonDocument.Parse(json);
            if (method.Contains("Key")) open = false;
            else if (doc.RootElement.GetProperty("type").GetString() == "mouseReleased")
            {
                double x = doc.RootElement.GetProperty("x").GetDouble();
                if (x == 0) open = !open;
                else
                {
                    selected = x == 1 ? "A" : "B";
                    changes++;
                    open = false;
                    if (selected == "B") { current = !navigate; cts.Cancel(); }
                }
            }
            return Task.CompletedTask;
        }
        var picker = new WebModePicker("Site", Script, Dispatch, () => [], _ => { }, current: () => current);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => picker.SelectAsync(["B"], cts.Token));
        Assert.Equal(navigate ? "B" : "A", selected);
        Assert.Equal(navigate ? 1 : 2, changes);
        Assert.Equal(navigate, picker.Uncertain);
    }

    [Fact]
    public async Task OutputKeepsFlowingWhileInputIsBlocked()
    {
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string large = new string('x', 1024 * 1024);
        using var reader = new StringReader(large + "\n");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await CliExchange.PumpAsync(() => received.Task, reader, line =>
        {
            Assert.Equal(large.Length, line.Length);
            received.SetResult();
        }, deadline.Token);
        Assert.True(received.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task CallbackFailureStopsPublishingAndCancellingDoesNotAwaitUncooperativeInput()
    {
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var reader = new StringReader("a\nb\n");
            int seen = 0;
            await Assert.ThrowsAsync<JsonException>(() => CliExchange.PumpAsync(() => blocked.Task, reader,
                _ => { seen++; throw new JsonException(); }, default));
            Assert.Equal(1, seen);
            using var cts = new CancellationTokenSource();
            var task = CliExchange.PumpAsync(() => blocked.Task, TextReader.Null, _ => { }, cts.Token);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(1)));
        }
        finally { blocked.TrySetResult(); }
    }

    [Theory]
    [InlineData(DesktopStatus.Blocked)]
    [InlineData(DesktopStatus.Failed)]
    [InlineData(DesktopStatus.Partial)]
    [InlineData(DesktopStatus.Cancelled)]
    public async Task FailedPostconditionPreservesTheConfirmedMutation(string failure)
    {
        var runner = new VerifiedPlanRunner();
        var id = Guid.NewGuid().ToString();
        PlanStep[] steps = [
            new("change", new("file", Op: "append"), Effect.Mutation, []),
            new("check", new("file", Op: "read"), Effect.Read, ["change"])];
        int count = 0;
        Task<DesktopActionResult> Run(DesktopActionRequest r, CancellationToken _)
        {
            count++;
            return Task.FromResult(r.Op == "append" ? new DesktopActionResult("feito")
                : new DesktopActionResult("não conferido", Success: false, Status: failure));
        }
        var result = await runner.RunAsync(id, steps, Run);
        Assert.Equal(DesktopStatus.Partial, result.Outcome);
        Assert.Equal(1, result.ConfirmedChanges);
        Assert.Contains("feito", result.HumanText);
        await runner.RunAsync(id, steps, Run);
        Assert.Equal(2, count);
        var blocked = await runner.RunAsync(Guid.NewGuid().ToString(),
            [new("check", new("file", Op: "read"), Effect.Read, [])],
            (_, _) => Task.FromResult(new DesktopActionResult("bloqueio", Success: false, Status: DesktopStatus.Blocked)));
        Assert.Equal(DesktopStatus.Blocked, blocked.Outcome);
        Assert.Equal(0, blocked.ConfirmedChanges);
    }

    [Fact]
    public void MissingSelectedFileIsNotOmitted()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "other.txt"), "data");
            var result = FolderOrganization.Execute(folder.FullName, default, _ => false, ["absent.txt"]);
            Assert.Equal(DesktopStatus.Blocked, result.Outcome());
            Assert.Contains("absent.txt", result.Text);
            Assert.True(File.Exists(Path.Combine(folder.FullName, "other.txt")));
            result = FolderOrganization.Execute(folder.FullName, default, _ => false, ["absent.txt", "other.txt"]);
            Assert.Equal(DesktopStatus.Partial, result.Outcome());
            Assert.Contains("absent.txt", result.Text);
            Assert.Contains("Movi e conferi 1", result.Text);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void CancellationPreservesTheFirstMove()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            foreach (string file in new[] { "a.txt", "b.txt" }) File.WriteAllText(Path.Combine(folder.FullName, file), "data");
            using var cts = new CancellationTokenSource();
            int i = 0;
            var result = FolderOrganization.Execute(folder.FullName, cts.Token, _ =>
                { if (++i == 2) cts.Cancel(); return false; }, ["a.txt", "b.txt"]);
            Assert.Equal(DesktopStatus.Partial, result.Outcome());
            Assert.Contains("Movi e conferi 1", result.Text);
            Assert.Contains("Interrompido", result.Text);
            Assert.Single(folder.GetFiles());
        }
        finally { folder.Delete(true); }
    }

    private sealed class CancellingReader(StringWriter sent, CancellationTokenSource source) : StringReader("")
    {
        public override ValueTask<string?> ReadLineAsync(CancellationToken token)
        {
            var delivery = JsonSerializer.Deserialize<DesktopDelivery>(sent.ToString())!;
            source.Cancel();
            return new(ReceiptAsync(delivery.Id));
        }

        private static async Task<string?> ReceiptAsync(Guid id)
        {
            await Task.Delay(100);
            return JsonSerializer.Serialize(new DesktopReceipt(id,
                new("Um arquivo movido", Success: false, Status: DesktopStatus.Partial)));
        }
    }

    [Fact]
    public async Task ClientWaitsForCorrelatedReceiptAfterCancellation()
    {
        using var cts = new CancellationTokenSource();
        using var writer = new StringWriter();
        using var reader = new CancellingReader(writer, cts);
        var result = await DesktopControlClient.ExchangeAsync(new("file", Op: "organize_by_extension"), writer, reader, cts.Token);
        var lines = writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal("cancel:" + JsonSerializer.Deserialize<DesktopDelivery>(lines[0])!.Id, lines[1]);
        Assert.Equal(DesktopStatus.Partial, result.Outcome());
        Assert.Equal("Um arquivo movido", result.Text);
    }
}

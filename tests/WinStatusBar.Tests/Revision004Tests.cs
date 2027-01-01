using WinStatusBar.Clip;
using WinStatusBar.Core.Integration;
using WinStatusBar.Core.Settings;
using Xunit;

namespace WinStatusBar.Tests;

public class Revision004Tests
{
    [Fact]
    public void SetupIncludesWindowFrameWhenFittingDifferentMonitors()
    {
        foreach (int dpi in new[] { 96, 120, 144, 192, 240, 288 })
        foreach (var work in new[] { new Rectangle(0, 0, 1280, 720), new Rectangle(-800, -30, 800, 480), new Rectangle(800, 50, 2560, 1200) })
        {
            var frame = new Size(16 * dpi / 96, 39 * dpi / 96);
            var centered = Setup.SetupWizard.FitBounds(work, frame, dpi, null);
            var moved = Setup.SetupWizard.FitBounds(work, frame, dpi, new Point(1500, -500));
            Assert.True(work.Contains(centered));
            Assert.True(work.Contains(moved));
            Assert.Equal(centered.Size, moved.Size);
            Assert.True(moved.Height - frame.Height > 96 * dpi / 96);
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("invalid", false)]
    [InlineData("120.0", false)]
    [InlineData("141.0.11.2", true)]
    public void RuntimeNeedsARealVersion(string? version, bool valid) =>
        Assert.Equal(valid, SetupChecks.ValidRuntimeVersion(version));

    [Fact]
    public void BootstrapperExitIsNotProofOfInstallation()
    {
        int attempts = 0;
        Assert.False(SetupChecks.RequireRuntime(() => true, () => ++attempts));
        Assert.Equal(0, attempts);
        foreach (var exit in new[] { 0, 1, 42 })
            Assert.Throws<InvalidOperationException>(() => SetupChecks.RequireRuntime(() => false, () => exit));
        Assert.Throws<TimeoutException>(() => SetupChecks.RequireRuntime(() => false, () => throw new TimeoutException()));
        Assert.True(SetupChecks.RequireRuntime(() => attempts != 0, () => ++attempts));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void ReceiptKeepsOriginalOutcomeSeparateFromRecheck()
    {
        var receipt = new SetupReceipt { Version = "1.0.0", Files = true, Registered = true };
        Assert.True(receipt.Partial);
        Assert.Contains("Parcial", receipt.Describe(true, "2.0.0"));
        receipt.Runtime = true;
        Assert.False(receipt.Partial);
        Assert.Contains("WebView2 não confirmado", receipt.Describe(false, "2.0.0"));
        receipt.LaunchRequested = false;
        Assert.True(receipt.Partial);
        receipt.Failed = true;
        Assert.Contains("Falha", receipt.Describe(true, "2.0.0"));
    }

    [Fact]
    public void LockedFilesAndFailedVerificationCannotReportRemoval()
    {
        string path = Path.GetTempFileName();
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Throws<InvalidOperationException>(() => SetupChecks.RequireRemoval("pasta", () => SetupChecks.EntryRemains(path)));
            Assert.Throws<UnauthorizedAccessException>(() => SetupChecks.RequireRemoval("registro", () => throw new UnauthorizedAccessException()));
        }
        finally { File.Delete(path); }
        SetupChecks.RequireRemoval("pasta", () => SetupChecks.EntryRemains(path));
    }

    [Fact]
    public void InventoryDistinguishesMissingSourcesEntriesAndGenuineEmptyResults()
    {
        var app = new InstalledApplication("1", "a", "", "1", null, null, null, false);
        Assert.Equal("0 de 0 aplicativos", new ApplicationInventory([], 5, 0, 0).Summary(0));
        Assert.Contains("indisponível", new ApplicationInventory([], 0, 5, 0).Summary(0));
        Assert.Contains("parcial", new ApplicationInventory([app], 5, 0, 1).Summary(1));
        for (int success = 0; success < 5; success++)
        {
            var result = new ApplicationInventory([app], success, 5 - success, 0);
            Assert.Contains("parcial", result.Summary(0));
            Assert.Contains("0 de 1", result.Summary(0));
            Assert.Contains("1 de 1", result.Summary(1));
        }
    }

    [Fact]
    public void SearchPreservesTitleAndCaptionAtDifferentDpiAndHeights()
    {
        foreach (double scale in new[] { 1, 1.25, 1.5, 2, 2.5, 3 })
        foreach (int pixels in new[] { 720, 800, 1024, 1280, 1920 })
        foreach (int height in new[] { 200, 500 })
        {
            double width = pixels / scale;
            var layout = SettingsSearchLayout.Measure(width, height);
            Assert.InRange(layout.Width, 1, 384);
            Assert.True(layout.Caption + 52 + (layout.Below ? 0 : layout.Width) <= width + .001);
            if (layout.Below) Assert.True(layout.Width + 16 <= width);
            if (height > 260 && width < 414) Assert.True(layout.Below);
        }
    }

    [Fact]
    public void ClipboardSeparatesLoadingEmptyPayloadPinnedAndMissingMedia()
    {
        var root = Directory.CreateTempSubdirectory("wsb-clip-usage-");
        try
        {
            using var store = new Store(root.FullName, load: false);
            Assert.Null(store.MeasureUsage());
            store.Adopt([]);
            Assert.Equal(0, store.MeasureUsage()!.Value.Count);
            var item = new ClipItem { Id = "abc", Kind = "files", PayloadBytes = 30, Backups = [Path.Combine(root.FullName, "file.bin")] };
            store.Items.Add(item);
            Assert.True(store.MeasureUsage()!.Value.Partial);
            File.WriteAllBytes(item.Backups[0], new byte[75]);
            Assert.Equal(new Store.Usage(1, 0, 105, 75, false), store.MeasureUsage());
            item.Pinned = true;
            Assert.Equal(new Store.Usage(1, 1, 105, 0, false), store.MeasureUsage());
            item.Pinned = false;
            Assert.Equal(75, store.MeasureUsage()!.Value.LimitedMedia);
        }
        finally { root.Delete(true); }
    }
}

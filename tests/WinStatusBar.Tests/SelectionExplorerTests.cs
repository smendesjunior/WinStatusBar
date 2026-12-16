using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public class SelectionExplorerTests
{
    private static readonly QuickTarget Target = new(0, 0, "explorer", "Explorador", []);
    private static readonly string FilePath = typeof(SelectionExplorerTests).Assembly.Location;
    private static readonly string Folder = Path.GetDirectoryName(FilePath)!;

    [Fact]
    public void ClosedWindowDoesNotSupplyASelection()
        => Assert.Same(Target, SelectionExplorer.Capture(Target));

    [Fact]
    public void KeepsExplorerOrderAndBindsToTab()
    {
        string[] files = [FilePath, Folder];
        var selection = SelectionExplorer.WithSelection(Target, 42, files);
        Assert.Equal(files, selection.Files);
        Assert.Equal("2 itens selecionados", selection.Selection);
        Assert.NotEqual(selection.Identity, SelectionExplorer.WithSelection(Target, 43, files).Identity);
    }

    [Fact]
    public void SingleFileShowsOnlyItsName()
        => Assert.Equal(Path.GetFileName(FilePath), SelectionExplorer.WithSelection(Target, 42, [FilePath]).Selection);

    [Fact]
    public void NoPartialSelectionWhenAnItemIsVirtualOrMissing()
    {
        Assert.Same(Target, SelectionExplorer.WithSelection(Target, 42, [FilePath, "shell:Downloads"]));
        Assert.Same(Target, SelectionExplorer.WithSelection(Target, 42, [FilePath, Path.Combine(Folder, Guid.NewGuid().ToString())]));
    }
}

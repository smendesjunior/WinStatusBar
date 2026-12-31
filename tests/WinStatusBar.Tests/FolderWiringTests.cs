using Xunit;

namespace WinStatusBar.Tests;

// Eventos WinUI que não podem ser disparados no host de testes.
public class FolderWiringTests
{
    private static string Panel(string path) => RepoSource.Read("src", "WinStatusBar", "Views", "Panels", path);

    [Fact]
    public void CloseRestoresTheSearchFieldAndReleasesPreviewsWithoutWaitingForUnloaded()
    {
        string flyout = Panel("RecentFolderFlyout.cs");
        Assert.Contains("session.Invalidate()", flyout);
        Assert.Contains("cancellationToken: listing.Token", flyout);
        Assert.Contains("button.Unloaded +=", flyout);
        Assert.DoesNotContain("Dictionary<RecentFolderItem, GridViewItem>", flyout);
        string prompt = RepoSource.Read("src", "WinStatusBar", "Views", "InlinePrompt.cs");
        Assert.Contains("cancellationToken.Register", prompt);
    }

    [Fact]
    public void FailedLaunchDoesNotDismissTheFolderOrSettings()
    {
        string flyout = Panel("RecentFolderFlyout.cs");
        Assert.DoesNotContain("flyout.Hide(); WindowsLauncherService", flyout);
        Assert.Contains("if (result.Requested)", flyout);
        Assert.Contains("if (result.Requested)", RepoSource.Read("src", "WinStatusBar", "Views", "BarWindow.xaml.cs"));
    }
}

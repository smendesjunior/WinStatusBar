using Xunit;

namespace WinStatusBar.Tests;

/// <summary>Regressões do layout dos painéis WinUI que não podem ser instanciados no projeto de testes.</summary>
public class PanelLayoutTests
{
    private static string Panel(string file) => RepoSource.Read("src", "WinStatusBar", "Views", "Panels", file);
    private static string Method(string signature) => ApiResumeSourceTests.Body(Panel("PanelKit.cs"), signature);

    [Fact]
    public void SummaryResizesTheScrollViewerEvenWhenNetworkHasTwoPages()
    {
        string network = Panel("NetworkDetailsPanel.cs");
        Assert.Contains("_root.Children.Add(_main)", network);
        Assert.Contains("_root.Children.Add(_speed.Root)", network);
        Assert.Contains("PanelKit.Body(_root, summaryHost: _main)", network);
        Assert.DoesNotContain("_main.SizeChanged", network);
        Assert.DoesNotContain("connections.Width =", network);

        string body = Method("public static ScrollViewer Body(");
        Assert.Contains("ScrollHosts.Add(summaryHost ?? content, scroll)", body);
        string fit = Method("public static void FitToSummary(");
        Assert.Contains("ScrollHosts.TryGetValue(body, out var scroll)", fit);
        Assert.Contains("scroll.Width = Math.Clamp(Math.Ceiling(needed), Width, MaxPanelWidth) + ScrollBarSpace", fit);
        Assert.DoesNotContain("body.Width =", fit);
    }

    [Fact]
    public void ScrollBarHasSpaceOutsideTheCardsAtEveryWidth()
    {
        Assert.Contains("const double ScrollBarSpace = 20", Panel("PanelKit.cs"));
        string body = Method("public static ScrollViewer Body(");
        Assert.Contains("Width = contentWidth + ScrollBarSpace", body);
        Assert.Contains("Padding = new Thickness(0, 0, ScrollBarSpace, 0)", body);
        Assert.Contains("HorizontalContentAlignment = HorizontalAlignment.Stretch", body);
        Assert.Contains("VerticalScrollBarVisibility = ScrollBarVisibility.Auto", body);
        Assert.Contains("HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled", body);
        string settings = Panel("SettingsDetailsPanel.cs");
        Assert.Contains("PanelKit.Body(body, contentWidth: 460)", settings);
        Assert.DoesNotContain("body.Margin =", settings);
        Assert.DoesNotContain("body.Width =", settings);
    }

    [Fact]
    public void FlyoutLeavesScrollingToThePanel()
    {
        string flyout = Method("public static Flyout CreateFlyout(");
        Assert.Contains("content is ScrollViewer", flyout);
        Assert.Contains("new Thickness(16, 16, 0, 16)", flyout);
        Assert.Contains("MaxPanelWidth + ScrollBarSpace + padding.Left + 2 * border", flyout);
        Assert.Contains("ScrollViewer.VerticalScrollModeProperty, ScrollMode.Disabled", flyout);
        Assert.Contains("ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled", flyout);
    }
}

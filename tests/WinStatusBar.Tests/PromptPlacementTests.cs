using WinStatusBar.Core.QuickActions;
using Xunit;

namespace WinStatusBar.Tests;

public sealed class PromptPlacementTests
{
    [Fact]
    public void ShortcutCentersAndPillStaysBelowTheBarOnNegativeMonitor()
    {
        Assert.Equal((-1400, 380), PromptPlacement.Position(-1920, 80, 0, 980, 880, 300, center: true));
        Assert.Equal((-1400, 92), PromptPlacement.Position(-1920, 80, 0, 980, 880, 300, center: false));
        Assert.Equal((-1400, 230), PromptPlacement.Position(-1920, 80, 0, 980, 880, 600, center: true));
    }

    [Fact]
    public void ManualPositionSurvivesGrowthUntilWorkAreaBoundary()
    {
        Assert.Equal((330, 425), PromptPlacement.Position(0, 80, 1800, 980, 880, 300, true, (330, 425)));
        Assert.Equal((330, 380), PromptPlacement.Position(0, 80, 1800, 980, 880, 600, true, (330, 425)));
        Assert.Equal((0, 80), PromptPlacement.Position(0, 80, 780, 480, 880, 600, true));
    }
}

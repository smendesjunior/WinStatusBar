using WinStatusBar.Core.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public class ClipSectionsTests
{
    [Fact]
    public void PinnedIsExclusiveEvenForTypedFilters()
    {
        foreach (var filter in new[] { "all", "text", "image", "link", "file", "code", "program" })
            Assert.False(ClipSections.Includes(filter, ClipSections.Pinned));
        Assert.True(ClipSections.Includes("pinned", ClipSections.Pinned));
        Assert.False(ClipSections.Includes("pinned", "text"));
    }

    [Fact]
    public void CountsStayInSyncWhenPinningAndUnpinning()
    {
        string[] sections = ["text", "link", "pinned", "text"];
        foreach (var first in new[] { "text", "pinned", "text" })
        {
            sections[0] = first;
            var counts = ClipSections.Count(sections);
            Assert.Equal(first == "text" ? 3 : 2, counts["all"]);
            Assert.Equal(sections.Length, counts["all"] + counts["pinned"]);
            foreach (string filter in new[] { "all", "text", "pinned", "link", "image" })
                Assert.Equal(sections.Count(k => ClipSections.Includes(filter, k)), counts.GetValueOrDefault(filter));
        }
    }

    [Fact]
    public void FullyPinnedHistoryHasAnEmptyGeneralTab()
    {
        var counts = ClipSections.Count(["pinned", "pinned"]);
        Assert.Equal(0, counts["all"]);
        Assert.Equal(2, counts["pinned"]);
    }
}

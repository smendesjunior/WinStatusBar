using WinStatusBar.Core.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public class ClipLinkTests
{
    [Fact]
    public void PrefersTheCopiedAnchorAndDecodesTextLocally()
    {
        const string html = """
            <html><title>Page</title><!--StartFragment-->
            <a href="https://example.org"><strong>Art</strong> &amp;
            Design</a><!--EndFragment--></html>
            """;
        var preview = ClipLink.From("www.example.org", html);
        Assert.Equal(new ClipLink("example.org", "Art & Design", "https://www.example.org/"), preview);
    }

    [Fact]
    public void UsesPageTitleOrHumanizesTheLastPathSegment()
    {
        const string url = "http://example.org:8080/docs/guia_de-edi%C3%A7%C3%A3o.html";
        Assert.Equal("Manual", ClipLink.From(url, "<TITLE>Manual</TITLE>").Title);
        var preview = ClipLink.From(url, null);
        Assert.Equal("guia de edição", preview.Title);
        Assert.Equal("http://example.org:8080/docs/guia_de-edição.html", preview.Address);
    }

    [Theory]
    [InlineData("https://user:private@example.org:8443/files?key=private#private", "https://example.org:8443/files")]
    [InlineData("ftp://user:private@example.org/data?key=private", "ftp://example.org/data")]
    [InlineData("mailto:name:private@example.org?subject=private", "mailto:name@example.org")]
    [InlineData("https://example.org/data%3Ftoken=private", "https://example.org/data")]
    public void HidesCredentialsQueriesAndFragmentsEvenInRepeatedLabels(string url, string expected)
    {
        var preview = ClipLink.From(url, $"<a>{url}</a>");
        Assert.Equal("example.org", preview.Host);
        Assert.Equal(expected, preview.Address);
        Assert.DoesNotContain("private", preview.ToString());
    }

    [Fact]
    public void MasksKeysBeforeConvertingSlugSeparators()
    {
        string token = "sk-proj-" + new string('x', 40);
        string url = "https://example.org/" + token;
        var preview = ClipLink.From(url, null);
        Assert.Equal("example.org", preview.Title);
        Assert.Equal(SecretMask.Mask(url), preview.Address);
        Assert.DoesNotContain(token, ClipLink.From(url, $"<title>{token}</title>").ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("www.")]
    [InlineData("file:///private")]
    [InlineData("javascript:private")]
    [InlineData("https://")]
    public void InvalidAddressesNeverEchoArbitraryClipboardText(string? value)
    {
        Assert.Equal(new ClipLink("Link", "Link", ""), ClipLink.From(value, "<title>private</title>"));
    }

    [Fact]
    public void IgnoresMetadataOutsideTheBoundedFragment()
    {
        var html = new string(' ', 20_000) + "<title>ignored</title>";
        Assert.Equal("example.org", ClipLink.From("https://example.org", html).Title);
    }
}

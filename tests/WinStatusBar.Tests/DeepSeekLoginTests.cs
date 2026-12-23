using WinStatusBar.Core.Ai;
using Xunit;

namespace WinStatusBar.Tests;

public class DeepSeekLoginTests
{
    [Theory]
    [InlineData("")]
    [InlineData("about:blank")]
    [InlineData("https://accounts.google.com/o/oauth2/v2/auth")]
    [InlineData("https://chat.deepseek.com/sign_in")]
    public void LoginCanOpenChildWindowButBackgroundChatCannot(string url)
    {
        const string page = "https://chat.deepseek.com/sign_in?redirect=%2F";
        Assert.True(DeepSeekChatBridge.AllowLoginPopup(true, page, url));
        Assert.False(DeepSeekChatBridge.AllowLoginPopup(false, page, url));
    }

    [Theory]
    [InlineData("https://chat.deepseek.com.evil.example/", "about:blank")]
    [InlineData("https://chat.deepseek.com@other.example/", "about:blank")]
    [InlineData("http://chat.deepseek.com/", "about:blank")]
    [InlineData("https://chat.deepseek.com:444/", "about:blank")]
    [InlineData("https://chat.deepseek.com/", "file:///c:/notes.txt")]
    [InlineData("https://chat.deepseek.com/", "javascript:void(0)")]
    [InlineData("https://chat.deepseek.com/", "https://localhost/")]
    public void OtherOriginsAndLocalTargetsAreBlocked(string page, string url)
        => Assert.False(DeepSeekChatBridge.AllowLoginPopup(true, page, url));
}

using WinStatusBar.Core.Metrics;
using Xunit;

namespace WinStatusBar.Tests;

public class WindowsThemeCatalogTests
{
    [Theory]
    [InlineData("[Theme]\nDisplayName=The Animal Kingdom\n", @"C:\T\Themes\The Anima\The Anima.theme", "The Animal Kingdom")]
    [InlineData("[Theme]\nDisplayName=@%SystemRoot%\\x.dll,-1\n", @"C:\T\Themes\Bing Fall\Bing Fall.theme", "Bing Fall")]
    [InlineData("[Theme]\n", @"C:\T\Themes\Bing Fall\Bing Fall.theme", "Bing Fall")]
    [InlineData("[Theme]\nDisplayName=Tema N\uFFFDo Salvo\n", @"C:\T\Themes\config (2)\config.theme", "Personalizado")]
    [InlineData("[Theme]\nDisplayName=Tema N+AOM-o Salvo\n", @"C:\T\Themes\Custom.theme", "Personalizado")]
    public void UserThemeNames(string text, string file, string expected)
        => Assert.Equal(expected, WindowsThemeCatalog.DisplayName(text, file));

    [Fact] public void EachSnapshotRetainsHomonymsAndTracksChangesByPath()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = folder.FullName, system = Path.Combine(path, "absent");
            string first = Path.Combine(path, "first.theme"), second = Path.Combine(path, "second.theme");
            File.WriteAllText(first, "[Theme]\nDisplayName=Shared");
            Assert.Single(WindowsThemeCatalog.Read(system, path));
            File.WriteAllText(second, "[Theme]\nDisplayName=Shared");
            var themes = WindowsThemeCatalog.Read(system, path);
            Assert.Equal(2, themes.Count);
            Assert.All(themes, t => Assert.Equal("Shared", t.Name));
            File.Delete(first);
            Assert.Equal(second, Assert.Single(WindowsThemeCatalog.Read(system, path)).Path);
        }
        finally { folder.Delete(true); }
    }

    [Fact] public void AccentRequestsUseSeparateFilesAndResolveRelativeAssets()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = folder.FullName;
            string current = Path.Combine(path, "current.theme");
            File.WriteAllText(current, "[Control Panel\\Desktop]\r\nWallpaper=wall.jpg\r\nOther=keep\r\n[VisualStyles]\r\nPath=%ThemeResourceFolder%\\skin.msstyles\r\nAutoColorization=0\r\n");
            string a = WindowsThemeCatalog.PrepareAccent(current, path, false, 0xff112233);
            string b = WindowsThemeCatalog.PrepareAccent(current, path, true, null);
            Assert.NotEqual(a, b);
            string text = File.ReadAllText(a);
            Assert.Contains("0XFF112233", text);
            Assert.Contains("Other=keep", text);
            Assert.Contains(@"Path=%ThemeResourceFolder%\skin.msstyles", text);
            Assert.Contains("Wallpaper=" + Path.Combine(path, "wall.jpg"), text);
            Assert.Contains("AutoColorization=1", File.ReadAllText(b));
            Assert.False(WindowsThemeCatalog.ConfirmedAccent(a, b, false, false, 0xff112233, 0xff112233));
            Assert.False(WindowsThemeCatalog.ConfirmedAccent(a, a, false, false, 0xff112233, 0xff112232));
        }
        finally { folder.Delete(true); }
    }
}

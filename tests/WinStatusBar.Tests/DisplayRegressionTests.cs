using Windows.UI;
using WinStatusBar.Core.QuickActions;
using WinStatusBar.Core.Settings;
using WinStatusBar.Interop;
using WinStatusBar.Services;
using WinStatusBar.Views;
using Xunit;
using static WinStatusBar.Interop.Win32;
using Color = Windows.UI.Color;

namespace WinStatusBar.Tests;

public sealed class DisplayRegressionTests
{
    [Fact]
    public void CanceledSessionPreservesBothReservations()
    {
        var bars = new HashSet<int> { 1, 2 };
        var removals = new List<int>();
        void Notify(uint msg, nint w)
        {
            foreach (var bar in bars.ToArray())
                if (WindowLifetime.ReleasesAppBar(msg, w) && bars.Remove(bar)) removals.Add(bar);
        }
        Notify(WM_QUERYENDSESSION, 0);
        Notify(WM_ENDSESSION, 0);
        Assert.Empty(removals);
        Notify(WM_ENDSESSION, 1);
        Notify(WM_DESTROY, 0);
        Assert.Equal(2, removals.Count);
        Assert.True(WindowLifetime.ReleasesAppBar(WM_DESTROY, 0));
    }

    [Fact]
    public void TransientEmptyEnumerationDefersReconciliation()
    {
        MonitorInfo[] monitors = [new(1, default, default, true, "A", 96), new(2, default, default, false, "B", 192)];
        Assert.Equal(["A", "B"], WindowLifetime.Wanted(monitors, true));
        Assert.Null(WindowLifetime.Wanted([], true));
        Assert.Null(WindowLifetime.Wanted([], false));
        Assert.Equal(["A", "B"], WindowLifetime.Wanted(monitors, true));
        Assert.Equal(["A"], WindowLifetime.Wanted(monitors, false));
        Assert.Equal(["B"], WindowLifetime.Wanted([monitors[1]], false));
    }

    [Theory]
    [InlineData(1080, 1800, 2, 1600, 380, 1080, 1200)]
    [InlineData(980, 420, 2, 800, 350, 980, 420)]
    [InlineData(1920, 1000, 1, 222, 180, 660, 222)]
    public void ChatBoundsFitTheEntireWorkArea(int width, int height, double scale, double desired, double fixedHeight, int w, int h)
    {
        var size = PromptPlacement.Size(width, height, scale, 660, desired, fixedHeight, 0, 0);
        Assert.Equal((w, h), size);
        var (x, y) = PromptPlacement.Position(-width, 24, 0, 24 + height, size.Width, size.Height, true, (48, 9000));
        Assert.InRange(x, -width, -size.Width);
        Assert.InRange(y, 24, height + 24 - size.Height);
    }

    [Fact]
    public void OldOpeningsCannotFocusTheNextChat()
    {
        var opening = new PanelOpening();
        int cleanup = 0;
        int old = opening.Begin();
        opening.Cleanup = () => cleanup++;
        opening.End();
        int current = opening.Begin();
        Assert.Equal(1, cleanup);
        Assert.False(opening.Current(old));
        Assert.True(opening.Current(current));
        Assert.False(opening.TryReveal(old));
        Assert.True(opening.TryReveal(current));
        Assert.False(opening.TryReveal(current));
        Assert.False(PanelOpening.CanReveal(false, 99));
        Assert.True(PanelOpening.CanReveal(false, 1000));
        Assert.True(PanelOpening.CanReveal(true, 10));
        opening.End();
        Assert.False(opening.Current(current));
    }

    [Fact]
    public void FailedCloakDoesNotClaimTheWindowWasHiddenOrRevealed()
    {
        Assert.False(WindowLifetime.CloakConfirmed(true, -1, null));
        Assert.False(WindowLifetime.CloakConfirmed(true, 0, 0));
        Assert.False(WindowLifetime.CloakConfirmed(false, -1, 1));
        Assert.False(WindowLifetime.CloakConfirmed(false, 0, 2));
        Assert.True(WindowLifetime.CloakConfirmed(false, 0, 0));
        Assert.True(WindowLifetime.CloakConfirmed(true, 0, 1));
    }

    [Fact]
    public void RecycledWindowAndNewForegroundAreNeverRestored()
    {
        var original = new WindowOwner(42, 2, 1234, 5678);
        Assert.True(original.CanRestore(1, 1, original));
        Assert.False(original.CanRestore(1, 1, original with { Process = 3 }));
        Assert.False(original.CanRestore(1, 1, original with { Created = 9999 }));
        Assert.False(original.CanRestore(1, 88, original));
        Assert.False(default(WindowOwner).CanRestore(1, 1, default));
    }

    [Theory]
    [InlineData(0x94, true)]
    [InlineData(0x77, true)]
    [InlineData(0x20, false)]
    public void TitleBarContrastUsesRelativeLuminance(byte level, bool dark)
    {
        var color = Color.FromArgb(255, level, level, level);
        Assert.Equal(dark, AdaptiveLogic.UseDarkText(color));
        Assert.Equal(color, AdaptiveLogic.EnsureContrast(color, dark));
    }

    [Fact]
    public void TranslucentThemeTextUsesItsActualContrast()
    {
        var background = Color.FromArgb(255, 119, 119, 119);
        var dark = Color.FromArgb(165, 0, 0, 0);
        var light = Color.FromArgb(255, 255, 255, 255);
        Assert.False(AdaptiveLogic.UseDarkText([background], dark, light));
        Assert.NotEqual(background, AdaptiveLogic.EnsureContrast(background, false, light));
    }

    [Fact]
    public void AGradientUsesOneReadableTextColorAcrossAllStops()
    {
        var stops = new[] { Color.FromArgb(255, 0, 0, 0), Color.FromArgb(255, 255, 255, 255) };
        bool dark = AdaptiveLogic.UseDarkText(stops);
        foreach (var color in stops)
        {
            double y = AdaptiveLogic.RelativeLuminance(AdaptiveLogic.EnsureContrast(color, dark));
            Assert.True((dark ? (y + .05) / .05 : 1.05 / (y + .05)) >= 4.5);
        }
    }

    [Fact]
    public void OldAdaptiveWorkCannotClearTheNewReader()
    {
        var cycle = new AdaptiveCycle();
        int first = cycle.Restart();
        Assert.True(cycle.TryStart(first));
        cycle.Stop();
        Assert.False(cycle.Complete(first));
        int second = cycle.Restart();
        Assert.True(cycle.TryStart(second));
        Assert.False(cycle.Complete(first));
        Assert.False(cycle.TryStart(second));
        Assert.True(cycle.Complete(second));
        Assert.True(cycle.TakePending());
        Assert.False(cycle.TakePending());
    }

    [Fact]
    public void UnsupportedBackdropStaysSolidUntilRetry()
    {
        var retry = new MaterialRetry();
        Assert.True(retry.CanTry(BackdropKind.Mica, 100));
        retry.Failed(BackdropKind.Mica, 100);
        Assert.False(retry.CanTry(BackdropKind.Mica, 140));
        Assert.True(retry.CanTry(BackdropKind.Acrylic, 140));
        Assert.True(retry.CanTry(BackdropKind.Mica, 31_000));
    }

    [Fact]
    public void AdaptiveCacheChecksOwnerMonitorThemeExpiryAndCapacity()
    {
        var cache = new AdaptiveCache<string>();
        var a = new WindowOwner(42, 2, 1234, 5678);
        var key = new LookKey(a, true, "screen1", true);
        cache.Set(key, "A", 0);
        Assert.Equal("A", cache.Read(key, 23));
        Assert.Null(cache.Read(key with { Owner = a with { Process = 3 } }, 23));
        Assert.Null(cache.Read(key with { Monitor = "screen2" }, 23));
        Assert.Null(cache.Read(key with { Dark = false }, 23));
        Assert.Null(cache.Read(key, 60_000));
        for (int i = 1; i <= 100; i++)
        {
            var k = key with { Owner = a with { Handle = i } };
            cache.Set(k, "active", i);
            cache.Set(k with { Active = false }, "inactive", i);
        }
        Assert.InRange(cache.Count, 1, 64);
        var last = key with { Owner = a with { Handle = 100 } };
        Assert.Equal("active", cache.Read(last, 100));
        cache.Forget(100);
        Assert.Null(cache.Read(last, 100));
        Assert.Null(cache.Read(last with { Active = false }, 100));
    }

    [Fact]
    public void ForegroundBurstsStayLocalAndIncludePreviousMonitor()
    {
        var screens = new[] { new RECT { Right = 100, Bottom = 100 }, new RECT { Left = 100, Right = 200, Bottom = 100 }, new RECT { Left = 200, Right = 300, Bottom = 100 } };
        var change = new DisplayChange(3, 42, screens[0], screens[1]);
        Assert.Equal([true, true, false], screens.Select(change.Affects));
        var burst = new AdaptiveBurst();
        for (int i = 0; i < 100; i++) burst.Request(i * 4, 500);
        Assert.True(burst.Running(400));
        Assert.False(burst.Running(901));
    }

    [Fact]
    public void VBlankTimeoutFallsBackWithoutOpeningAnotherWait()
    {
        int pulses = 0;
        const string device = "synthetic-display";
        var first = VerticalBlankLease.TryAcquire(device, 0, () => pulses++);
        Assert.NotNull(first);
        Assert.False(first.Expired(100));
        Assert.True(first.Expired(1200));
        first.Stop();
        first.Pulse();
        Assert.Equal(0, pulses);
        Assert.Null(VerticalBlankLease.TryAcquire(device, 1500, () => pulses++));
        first.Release();
        var next = VerticalBlankLease.TryAcquire(device, 2000, () => pulses++);
        Assert.NotNull(next);
        next.Pulse();
        Assert.Equal(1, pulses);
        next.Release();
    }

    [Fact]
    public void AFailedSubscriberDoesNotSkipTheNextFrame()
    {
        var frames = new List<double>();
        Action<double> draw = _ => throw new ObjectDisposedException("effect");
        draw += frames.Add;
        FrameCadence.Dispatch(draw, 1.25);
        Assert.Equal([1.25], frames);
    }

    [Theory]
    [InlineData(uint.MaxValue, 0)]
    [InlineData(0u, 530)]
    [InlineData(15000u, 15000)]
    [InlineData(500u, 500)]
    public void CaretRespectsSystemInterval(uint value, int interval)
        => Assert.Equal(interval, WindowLifetime.CaretInterval(value));
}

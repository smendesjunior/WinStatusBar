using WinStatusBar.Core;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Metrics;
using WinStatusBar.Core.Settings;
using WinStatusBar.Services;
using WinStatusBar.Views;
using Xunit;
using Color = Windows.UI.Color;

namespace WinStatusBar.Tests;

public class BarRevisionTests
{
    [Fact]
    public void MaskIsClippedAtViewportAndInvisibleWhenOnlyHaloWouldRemain()
    {
        Assert.Null(GlowRim.Clip(-40, 6, 40, 36, 0, 0, 100, 48));
        Assert.Null(GlowRim.Clip(100, 6, 40, 36, 0, 0, 100, 48));
        Assert.Null(GlowRim.Clip(15, 48, 40, 36, 0, 0, 100, 48));
        Assert.Null(GlowRim.Clip(15, 6, 40, 36, 20, 0, 20, 48));
        Assert.Equal((16f, 0f, 0f, 0f), GlowRim.Clip(20, 6, 40, 36, 30, 0, 100, 48)!.Value);
        Assert.Equal((0f, 3f, 36f, 0f), GlowRim.Clip(90, 3, 40, 36, 30, 0, 100, 48)!.Value);
        Assert.Equal((0f, 0f, 0f, 0f), GlowRim.Clip(10, 6, 40, 36, 0, 0, 100, 48)!.Value);
    }

    [Fact]
    public void TransientMaskFailureCanRecoverOnFramesAndPersistentFailureStops()
    {
        var retry = new GlowMaskRetry();
        retry.Failed(10);
        Assert.False(retry.Ready(259));
        Assert.True(retry.Ready(260));
        retry.Reset();
        int attempts = 0;
        for (long now = 100; now <= 30_000; now += 10)
            if (retry.Ready(now)) { retry.Failed(now); attempts++; }
        Assert.Equal(4, attempts);
        retry.Reset();
        Assert.True(retry.Ready(30_001));
    }

    [Fact]
    public void StableCompactFontIsMeasuredFromItsNativeSizeEveryTime()
    {
        var compact = BarSpace.TextScale(16, 20, .7);
        Assert.Equal((11.2, 14d), compact);
        for (int i = 0; i < 4; i++) Assert.Equal(compact, BarSpace.TextScale(16, 20, .7));
        Assert.Equal((16d, 20d), BarSpace.TextScale(16, 20, 1));
        Assert.Equal((9d, 0d), BarSpace.TextScale(10, 0, .7));
    }

    [Fact]
    public void LayoutReactsToOrderRemovalAndDpiButNotTheSameShortcuts()
    {
        static string Key(string[] buttons, double dpi = 1) =>
            BarSpace.LayoutKey(1280, 220, "pt", 1, dpi, buttons, ["cpu", "shortcuts"], ["Codex"], true, false);
        var full = Key(["A", "B", "C", "D", "E", "F", "G", "H"]);
        Assert.NotEqual(full, Key([]));
        Assert.NotEqual(Key(["A", "B"]), Key(["B", "A"]));
        Assert.NotEqual(Key(["A"]), Key(["A"], 1.5));
        Assert.Equal(full, Key(["A", "B", "C", "D", "E", "F", "G", "H"]));
    }

    [Fact]
    public void RetryPreservesLastGoodIconAndReconcilesShellBeforeAddingAgain()
    {
        var released = new List<nint>();
        using var tray = new TrayRegistration(released.Add);
        var calls = new List<bool>();
        bool fail = true;
        bool Send(nint icon, string tip, bool add) { calls.Add(add); return !fail && add; }
        tray.Publish(11, "A", false, Send);
        Assert.False(tray.Present);
        Assert.Equal(1000, tray.RetryMilliseconds);
        Assert.Empty(released);
        fail = false;
        tray.Publish(0, "B", false, Send);
        Assert.Equal(new[] { true, false, true }, calls);
        Assert.True(tray.Present);
        Assert.Equal(0, tray.RetryMilliseconds);
        tray.Publish(12, "B", false, Send);
        Assert.False(tray.Present);
        Assert.Equal((nint)11, tray.Icon);
        Assert.Equal((nint)12, Assert.Single(released));
        tray.Publish(0, "B", false, (_, _, add) => !add);
        Assert.True(tray.Present);
        for (int i = 0; i < 30; i++) tray.Failed();
        Assert.Equal(32000, tray.RetryMilliseconds);
        tray.Dispose();
        tray.Publish(0, "B", false, (_, _, _) => throw new Exception());
        tray.Dispose();
        Assert.Equal(new nint[] { 12, 11 }, released);
    }

    [Fact]
    public void EveryIconHandleIsFreedOnce()
    {
        var freed = new HashSet<nint>();
        void Release(nint icon) => Assert.True(freed.Add(icon));
        using (var tray = new TrayRegistration(Release))
            for (int i = 1; i <= 100; i++)
            {
                var chosen = TrayRegistration.SelectIcon(i, i + 100, Release);
                Assert.Equal((nint)(i + 100), chosen);
                tray.Publish(chosen, "X", false, (_, _, _) => true);
            }
        Assert.Equal(200, freed.Count);
        Assert.Equal((nint)7, TrayRegistration.SelectIcon(7, 0, Release));
        Assert.Equal((nint)8, TrayRegistration.SelectIcon(8, 8, Release));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PowerReadDoesNotAuthorizeProgrammaticEventsOrOldGenerations(bool oldFirst)
    {
        var session = new PowerPreferenceSession();
        long old = session.BeginRead(), current = session.BeginRead();
        int writes = 0, applied = 0;
        void Apply(PowerPreferences value)
        {
            Assert.Equal(20u, value.Threshold);
            applied++;
            if (session.TakeChange(_ => true)) writes++;
        }
        void Old() => session.Publish(old, new(null, null, 10, 90), Apply);
        if (oldFirst) Old();
        Assert.False(session.TakeChange(_ => true));
        session.Publish(current, new(null, null, 20, 70), Apply);
        if (!oldFirst) Old();
        Assert.Equal(1, applied);
        Assert.Equal(0, writes);
        Assert.False(session.TakeChange(p => p.Threshold != 20));
        Assert.True(session.TakeChange(p => p.Threshold != 30));
        Assert.False(session.TakeChange(_ => true));
        session.BeginRead();
        Assert.False(session.Current(current));
    }

    [Theory]
    [InlineData(0x56, HotkeyModifiers.Win, HotkeyAction.Clipboard)]
    [InlineData(0xBE, HotkeyModifiers.Win, HotkeyAction.Emoji)]
    [InlineData(0x20, HotkeyModifiers.Alt, HotkeyAction.Command)]
    public void ShortcutRecoveryRequiresANewGesture(int key, HotkeyModifiers mods, HotkeyAction action)
    {
        var router = new HotkeyRouter();
        router.Set("Alt+Space");
        HotkeyAction Press() => router.Handle(key, true, mods, true, true);
        Assert.Equal(action, Press());
        router.Reconcile(_ => null, 0, 0);
        Assert.Equal(HotkeyAction.Swallow, Press());
        router.Reconcile(k => k == key, 12, 0);
        Assert.Equal(HotkeyAction.Swallow, Press());
        router.Reconcile(_ => false, 12, 1);
        Assert.Equal(action, Press());
        router.Handle(key, false, mods, true, true);
        router.Reconcile(k => k == key, 12, 2);
        Assert.Equal(HotkeyAction.Pass, Press());
        router.Reconcile(_ => false, 12, 3);
        Assert.Equal(action, Press());
        router.Record(12, 10, _ => throw new Exception());
        router.Reconcile(_ => false, 13, 4);
        Assert.False(router.IsRecording);
        Assert.Equal(HotkeyAction.Pass, router.Handle(key, true, mods, true, true, previouslyDown: true));
        router.Handle(key, false, mods, true, true);
        Assert.Equal(action, Press());
    }

    [Theory]
    [InlineData("Active", "")]
    [InlineData("Suspend", "ChargeCapacity=\"0\"")]
    [InlineData("ConnectedStandby", "Discharge=\"NaN\"")]
    [InlineData("ScreenOff", "FullChargeCapacity=\"-1\"")]
    public void IncompleteLevelsRetainClippedTimeOnly(string state, string attrs)
    {
        var report = WindowsBatteryReport.Parse($"""
            <BatteryReport xmlns="http://schemas.microsoft.com/battery/2012">
              <ReportInformation><ScanTime>2026-11-06T12:00:00Z</ScanTime></ReportInformation>
              <UsageEntry Timestamp="2026-11-06T10:00:00Z" Duration="72000000000" EntryType="{state}" {attrs} />
              <UsageEntry Timestamp="2026-11-06T11:00:00Z" Duration="18000000000" EntryType="Active" Ac="0" FullChargeCapacity="100" ChargeCapacity="0" Discharge="0"/>
            </BatteryReport>
            """);
        var from = report.Generated.AddHours(-2);
        Assert.Single(report.Spans);
        Assert.Equal(TimeSpan.FromMinutes(90), report.Duration(null, from, report.Generated));
        Assert.Equal(TimeSpan.FromMinutes(50), report.Duration(state, from.AddMinutes(10), from.AddHours(1)));
        Assert.Null(report.Summarize(from, from.AddHours(1)).Percent);
        Assert.Equal(0d, report.Summarize(from, report.Generated).Percent);
        Assert.Equal(TimeSpan.FromMinutes(30), report.Summarize(from, report.Generated).Covered);
        Assert.Equal(TimeSpan.Zero, report.Duration(null, from.AddMinutes(90), report.Generated));
    }

    [Fact]
    public void RecoveryDoesNotRearmAJustSwallowedKeyFromOneAmbiguousZero()
    {
        var router = new HotkeyRouter();
        router.Set("F9");
        HotkeyAction Press(long now) => router.Handle(0x78, true, HotkeyModifiers.None, false, false, now: now);
        Assert.Equal(HotkeyAction.Command, Press(4900));
        router.Reconcile(_ => false, 1, 5000);
        Assert.Equal(HotkeyAction.Swallow, Press(5150));
        Assert.Equal(HotkeyAction.Swallow, Press(5250));
        Assert.Equal(HotkeyAction.Command, Press(8000));
    }

    [Fact]
    public void WallpaperUsesUnderlyingBlockAndContrastFloorOverridesHysteresis()
    {
        var dark = Color.FromArgb(255, 0, 0, 0);
        var light = Color.FromArgb(255, 255, 255, 255);
        var samples = AdaptiveLogic.Wallpaper([(32, dark)], [(32, light), (96, light)]);
        Assert.Equal(dark, samples[0].Color);
        Assert.Equal(light, samples[1].Color);
        Assert.False(AdaptiveLogic.UseDarkText([Color.FromArgb(255, 118, 118, 118)], Color.FromArgb(210, 0, 0, 0), light, true));
        Assert.True(AdaptiveLogic.DarkTextFor(.19, false));
        Assert.False(AdaptiveLogic.DarkTextFor(.17, true));
        Assert.True(AdaptiveLogic.DarkTextFor(.18, true));
        Assert.False(AdaptiveLogic.DarkTextFor(.18, false));
        Assert.Empty(AdaptiveLogic.Wallpaper([], []));
    }

    [Theory]
    [InlineData(1920, 1080, 1)]
    [InlineData(1366, 768, 2)]
    [InlineData(1024, 768, 3)]
    [InlineData(800, 600, 2.5)]
    public void QuotaColumnsStayInCurrentWorkArea(int width, int height, double scale)
    {
        var work = BarSpace.FlyoutSpace(width, height, scale);
        Assert.Equal(height / scale - 16, work.Height);
        double available = Math.Min(840, work.Width) - 52;
        foreach (bool api in new[] { true, false })
        {
            var columns = BarSpace.QuotaColumns(available, api, 380, 20, 16);
            double used = columns.Pivot ? columns.Column + 34 : api ? columns.Column * 2 + 20 : columns.Column;
            Assert.InRange(used, 1, available);
            Assert.Equal(api && available < 780, columns.Pivot);
        }
    }

    [Fact]
    public void UtcSelectionFollowsTheDayNotItsIndex()
    {
        var start = DateTimeOffset.UnixEpoch;
        var days = Enumerable.Range(1, 30).Select(i => new ApiUsageDay(start.AddDays(i).ToOffset(TimeSpan.FromHours(-3)), 1, 2, 3)).ToArray();
        Assert.Equal((0, false), UsageChartGeometry.Selection(days, null));
        Assert.Equal((10, false), UsageChartGeometry.Selection(days, new DateOnly(1970, 1, 11)));
        Assert.Equal((9, false), UsageChartGeometry.Selection(days[1..], new DateOnly(1970, 1, 11)));
        Assert.Equal((0, true), UsageChartGeometry.Selection(days, new DateOnly(1970, 1, 1)));
        Assert.Equal((-1, false), UsageChartGeometry.Selection([], new DateOnly(1970, 1, 1)));
    }
}

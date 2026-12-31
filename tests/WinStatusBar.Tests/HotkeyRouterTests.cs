using System.Runtime.InteropServices;
using WinStatusBar.Core.Settings;
using WinStatusBar.Services;
using Xunit;
using static WinStatusBar.Core.Settings.HotkeyAction;
using M = WinStatusBar.Core.Settings.HotkeyModifiers;

namespace WinStatusBar.Tests;

public class HotkeyRouterTests
{
    [Theory]
    [InlineData("A")]
    [InlineData("Number1")]
    [InlineData("Shift+A")]
    [InlineData("Space")]
    [InlineData("Alt+Tab")]
    [InlineData("Alt+F4")]
    [InlineData("Ctrl+Alt+Delete")]
    [InlineData("Win+V")]
    [InlineData("Win+190")]
    [InlineData("Win+186")]
    [InlineData("Win+191")]
    [InlineData("Ctrl+Control+A")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl++Space")]
    [InlineData("Ctrl+1,2")]
    public void RefusesTypingMalformedAndConflictingKeys(string raw) => Assert.Empty(HotkeyRouter.Format(raw));

    [Theory]
    [InlineData("Alt+Space")]
    [InlineData("Ctrl+Space")]
    [InlineData("F9")]
    [InlineData("Ctrl+Shift+F12")]
    [InlineData("Ctrl+Number1")]
    public void SupportsNonTextKeysAndExplicitShortcuts(string raw) => Assert.Equal(raw, HotkeyRouter.Format(raw));

    [Theory]
    [InlineData(0x56, M.Win, HotkeyAction.Clipboard)]
    [InlineData(0xBE, M.Win, Emoji)]
    [InlineData(0xBF, M.Win, Emoji)]
    [InlineData(0x20, M.Alt, Command)]
    public void EachPressAndItsReleaseHaveOneOwner(int key, M modifiers, HotkeyAction action)
    {
        var router = new HotkeyRouter();
        router.Set("Alt+Space");
        Assert.Equal(action, router.Handle(key, true, modifiers, true, true));
        router.Set("F9");
        for (int i = 0; i < 3; i++) Assert.Equal(Swallow, router.Handle(key, true, M.None, false, false));
        Assert.Equal(Pass, router.Handle(0x41, false, M.None, false, false));
        Assert.Equal(Swallow, router.Handle(key, false, M.None, false, false));
        Assert.Equal(Pass, router.Handle(key, false, M.None, false, false));
    }

    [Fact]
    public void NeitherTypingNorDisabledClipboardIsHijackedMidPress()
    {
        var router = new HotkeyRouter();
        router.Set("Win+V");
        Assert.Equal(Pass, router.Handle(0x56, true, M.Win, false, false));
        Assert.Equal(Pass, router.Handle(0x56, true, M.Win, true, true));
        Assert.Equal(Pass, router.Handle(0x56, false, M.None, true, true));
        Assert.Equal(HotkeyAction.Clipboard, router.Handle(0x56, true, M.Win, true, true));
        Assert.Equal(Pass, router.Handle(0x41, true, M.None, true, true));
        router.Set("Ctrl+A");
        Assert.Equal(Pass, router.Handle(0x41, true, M.Ctrl, true, true));
    }

    [Theory]
    [InlineData(12, 25, false)]
    [InlineData(11, 35, false)]
    [InlineData(11, 25, true)]
    public void NoCaptureAfterFocusLossTimeoutOrHide(int owner, long now, bool cancel)
    {
        int saved = 0;
        var router = new HotkeyRouter();
        router.Record(11, 35, _ => saved++);
        if (cancel) router.CancelRecording();
        Assert.Equal(Pass, router.Handle(0x41, true, M.None, true, true, owner, now));
        Assert.False(router.IsRecording);
        Assert.Equal(0, saved);
    }

    [Fact]
    public void RecordingDoesNotCommitTypedCharactersAndPairsNewShortcutBeforeConfigurationChanges()
    {
        var router = new HotkeyRouter();
        router.Set("Alt+Space");
        var saved = new List<string?>();
        router.Record(1, 25, saved.Add);
        Assert.Equal(Capture, router.Handle(0x41, true, M.None, true, true, 1, 10));
        Assert.Equal("", Assert.Single(saved));
        Assert.Equal(Swallow, router.Handle(0x41, false, M.None, true, true));
        router.Record(1, 25, saved.Add);
        Assert.Equal(Capture, router.Handle(0x78, true, M.None, true, true, 1, 15));
        Assert.Equal("F9", saved.Last());
        Assert.Equal(Swallow, router.Handle(0x78, false, M.None, true, true));
        router.Set("F9");
        Assert.Equal(Command, router.Handle(0x78, true, M.None, true, true));
    }

    [Fact]
    public void AltGrTypingIsDistinctFromACtrlAltShortcut()
    {
        var router = new HotkeyRouter();
        router.Set("Ctrl+Alt+Q");
        Assert.Equal(Pass, router.Handle(0x51, true, M.Ctrl | M.Alt | M.AltGr, true, true));
        Assert.Equal(Pass, router.Handle(0x51, false, M.None, true, true));
        Assert.Equal(Command, router.Handle(0x51, true, M.Ctrl | M.Alt, true, true));
    }

    [Fact]
    public void VoiceRequiresTheSelectedAppPackageAndPropagatesRejectedBatches()
    {
        var claude = new VoiceShortcut.Target(44, 111, "AnthropicPBC.Claude_fnn82j28hfe8t", "Claude");
        var batches = new List<ushort[]>();
        bool Try(bool chatGpt, VoiceShortcut.Target expected) =>
            VoiceShortcut.TrySend(chatGpt, "Alt+Shift+F11", expected, () => expected,
                _ => false, keys => { batches.Add(keys); return false; });
        Assert.False(Try(true, claude));
        Assert.False(Try(false, claude with { Package = "NotClaude" }));
        Assert.False(Try(false, claude with { Name = "Other" }));
        Assert.False(Try(false, claude with { Window = 0 }));
        Assert.Empty(batches);
        Assert.False(Try(false, claude));
        Assert.Equal(new ushort[] { 0x12, 0x10, 0x7A }, Assert.Single(batches));
    }

    [Fact]
    public void VoiceNeverEmitsEventsIfIdentityFocusOrKeyStateChanged()
    {
        var target = new VoiceShortcut.Target(42, 17, "OpenAI.Codex_2p2nqsd0c76g0", "ChatGPT");
        int sent = 0;
        bool Try(VoiceShortcut.Target? current, int held = 0, string combo = "Ctrl+Shift+F9") =>
            VoiceShortcut.TrySend(true, combo, target, () => current, key => key == held, keys => { sent++; return true; });
        Assert.False(Try(null));
        Assert.False(Try(target with { Window = 43 }));
        Assert.False(Try(target with { Process = 19 }));
        Assert.False(Try(target with { Package = "Other" }));
        Assert.False(Try(target with { Name = "other" }));
        Assert.False(Try(target, 0x11));
        Assert.False(Try(target, 0x5B));
        Assert.False(Try(target, 0x78));
        Assert.False(Try(target, combo: "Alt+F4"));
        Assert.False(Try(target, combo: "Ctrl++A"));
        Assert.False(Try(target, combo: "A"));
        Assert.Equal(0, sent);
        Assert.True(Try(target));
        Assert.Equal(1, sent);
    }

    [Fact]
    public void DefaultDiagnosticsDoesNotGenerateLocalDetails()
    {
        int reads = 0;
        string Local() { reads++; return @"C:\Users\Ficticio\ProjetoPrivado\arquivo.txt token-secreto"; }
        var report = new SupportDiagnostics(new Version(2, 3, 4), 20261212010203, new Version(10, 0, 24000), Architecture.X64,
            new Version(10, 0, 1), Architecture.X64);
        string support = report.Preview(false, Local);
        Assert.Equal(0, reads);
        Assert.Contains("2.3.4", support);
        Assert.Contains("20261212010203", support);
        Assert.Contains("24000", support);
        Assert.DoesNotContain("Users", support);
        Assert.DoesNotContain("ProjetoPrivado", support);
        Assert.DoesNotContain("token-secreto", support);
        Assert.Contains("ProjetoPrivado", report.Preview(true, Local));
        Assert.Equal(1, reads);
    }
}

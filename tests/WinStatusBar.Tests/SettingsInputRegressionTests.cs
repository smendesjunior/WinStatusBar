using Xunit;

namespace WinStatusBar.Tests;

public class SettingsInputRegressionTests
{
    private static string View(string file) => RepoSource.Read("src", "WinStatusBar", "Views", file);

    [Fact]
    public void VoiceDoesNotSendBlindKeystrokesOrAssumeTheAppIsReadyAfterADelay()
    {
        string source = View("BarWindow.Command.cs");
        source = source[source.IndexOf("private MenuFlyout BuildVoiceMenu()")..source.IndexOf("private void UpdateEditUi()")];
        Assert.DoesNotContain("Task.Delay(1500)", source);
        Assert.DoesNotContain("GetProcessesByName", source);
        Assert.DoesNotContain("keybd_event", RepoSource.Read("src", "WinStatusBar", "Services", "VoiceShortcut.cs"));
    }

    [Fact]
    public void RecordingIsBoundToTheActiveSettingsWindowAndCurrentPage()
    {
        string source = View("SettingsWindow.xaml.cs");
        Assert.Contains("CancelHotkeyRecording", source[source.IndexOf("private void HideForReuse()")..source.IndexOf("public void ShowPage(")]);
        Assert.Contains("CancelHotkeyRecording", source[source.IndexOf("private void OnNavSelectionChanged(")..source.IndexOf("private void OnInstallClaude(")]);
        Assert.Contains("CancelHotkeyRecording", View("SettingsWindow.Topics.cs"));
        string row = View("SettingsWindow.Extras.cs");
        Assert.Contains("WindowActivationState.Deactivated", row);
        Assert.Contains("record.LostFocus", row);
    }

    [Fact]
    public void SearchRealizesModuleAndMovesKeyboardFocusToResult()
    {
        string source = View("SettingsWindow.Navigation.cs");
        source = source[source.IndexOf("private async void RevealSetting")..];
        Assert.Contains("ModulesList.ScrollIntoView(", source);
        Assert.Contains(".Focus(FocusState.Keyboard)", source);
        Assert.Contains("StartBringIntoView(", source);
        Assert.Contains("RaiseNotificationEvent(", source);
    }

    [Fact]
    public void AiOrderOffersLabeledCommandsAndKeyboardReordering()
    {
        string source = View("SettingsWindow.AiOrder.cs");
        Assert.Contains("AutomationProperties.Name=\"{Binding QuotaName}\"", source);
        Assert.Contains("VirtualKey.Up", source);
        Assert.Contains("VirtualKey.Down", source);
        Assert.Contains("DropResult", source);
        Assert.Contains("FocusState.Keyboard", source);
    }

    [Fact]
    public void ClipboardButtonsCannotReadTheFullLocalDiagnostic()
    {
        string source = View("SettingsWindow.xaml.cs");
        Assert.DoesNotContain("dp.SetText(DiagnosticsText.Text)", source);
        Assert.DoesNotContain("AppContext.BaseDirectory", View("SettingsWindow.About.cs").Split("// ---- Sobre:")[0]);
    }

    [Fact]
    public void LargeChangelogSelectsASingleVersionAndHandlesCrLf()
    {
        var entries = Enumerable.Range(0, 200).Select(i => $"## [3.{i}.1] - 2026-11-09\r\n### Adicionado\r\n" +
            string.Concat(Enumerable.Range(0, 100).Select(j => $"- item {i}/{j}\r\n")));
        var catalog = new Core.Integration.ChangelogIndex("# Changelog\r\n" + string.Concat(entries));
        Assert.Equal(200, catalog.Versions.Count);
        var selected = catalog.Read(193);
        Assert.Equal("3.193.1", selected.Version);
        var section = Assert.Single(selected.Sections);
        Assert.Equal(100, section.Items.Count);
        Assert.Equal("item 193/99", section.Items.Last().Text);
        Assert.Equal("3.199.1", catalog.Read(199).Version);
    }

    [Fact]
    public void ChangelogIsReleasedOnHideOrCollapseAndOnlyShowsTheSelectedVersion()
    {
        string source = View("SettingsWindow.Updates.cs");
        Assert.DoesNotContain("foreach (var entry in versions)", source);
        Assert.Contains("changes.Collapsed", source);
        Assert.Contains("_releaseChangelog", View("SettingsWindow.xaml.cs"));
    }
}

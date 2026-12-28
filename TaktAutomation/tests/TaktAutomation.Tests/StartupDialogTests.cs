using Xunit;

namespace TaktAutomation.Tests;

public sealed class StartupDialogTests
{
    [Fact]
    public void StartupDialogSwitchTakesNoValue()
    {
        var args = new Args(["start", "--dismiss-startup-dialogs", "--mosaic", "test"]);
        Assert.Equal(["start"], args.Positional);
        Assert.True(args.Flag("--dismiss-startup-dialogs"));
        Assert.Equal("test", args.Option("--mosaic"));
        args.EnsureAllUsed();
    }

    [Fact]
    public void BuildAllSwitchTakesNoValue()
    {
        var args = new Args(["build", "--all", "--changed", "a.st"]);
        Assert.Equal(["build"], args.Positional);
        Assert.True(args.Flag("--all"));
        Assert.Equal(["a.st"], args.Options("--changed"));
        args.EnsureAllUsed();
    }

    [Theory]
    [InlineData("TAboutBox", "O programu Mosaic", "OK")]
    [InlineData("TAboutBox", "About Mosaic", "OK")]
    [InlineData("TSelectProjectDlg", "Otevřít - Projekt/Skupinu projektů", "Storno")]
    [InlineData("TSelectProjectDlg", "Open - Project/Project group", "Cancel")]
    public void KnownStartupDialogHasAnAllowedButton(string windowClass, string caption, string button) =>
        Assert.Contains(button, StartupDialogs.ButtonsFor(windowClass, caption));

    [Fact]
    public void ProjectPickerIsNeverConfirmed()
    {
        Assert.DoesNotContain("OK", StartupDialogs.ButtonsFor("TSelectProjectDlg", "Open - Project/Project group"));
        Assert.Empty(StartupDialogs.ButtonsFor("TAboutBox", "Other application"));
        Assert.Empty(StartupDialogs.ButtonsFor("TNewUpdatesNotifyForm", "About Mosaic"));
    }
}

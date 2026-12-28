using Xunit;
using static TaktAutomation.MosaicStartupPlacement;

namespace TaktAutomation.Tests;

public sealed class StartupPlacementTests
{
    [Theory]
    [InlineData("display2", true)]
    [InlineData(@"\\.\DISPLAY2", true)]
    [InlineData("primary", true)]
    [InlineData("DISPLAY3", false)]
    public void MatchesWindowsDisplayNames(string requested, bool expected) =>
        Assert.Equal(expected, Matches(requested, @"\\.\DISPLAY2", true));

    [Theory]
    [InlineData("primary", 1)]
    [InlineData("1", 1)]
    [InlineData("secondary", 2)]
    [InlineData("2", 2)]
    [InlineData("3", 3)]
    [InlineData("DISPLAY164", 3)]
    [InlineData("4", 0)]
    [InlineData("0", 0)]
    public void SelectsPrimaryFirstThenOtherMonitorsByPosition(string requested, int expected)
    {
        Display[] displays =
        [
            new(3, @"\\.\DISPLAY164", false, new Rect(1920, 0, 4480, 1440), default),
            new(2, @"\\.\DISPLAY162", false, new Rect(-1280, 0, 0, 1024), default),
            new(1, @"\\.\DISPLAY161", true, new Rect(0, 0, 1920, 1200), default),
        ];
        Assert.Equal((nint)expected, SelectDisplay(requested, displays).Handle);
    }

    [Fact]
    public void SecondaryIsUnavailableWithOneScreen() =>
        Assert.Equal((nint)0, SelectDisplay("secondary", [new(1, "DISPLAY161", true, default, default)]).Handle);

    [Fact]
    public void PlacesWindowOnMonitorToTheLeftWithoutResizing()
    {
        var window = new Rect(1700, 40, 2300, 540);
        var source = new Rect(0, 40, 1920, 1040);
        var target = new Rect(-1280, 0, 0, 984);
        Assert.Equal(new Rect(-600, 0, 0, 500), MoveBetweenWorkAreas(window, source, target));
    }
}

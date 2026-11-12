using System.Text.Json;

namespace MultiExplorer.Tests;

public sealed class SearchDialogPositionTests
{
    [Theory]
    [InlineData(1920, 0)]
    [InlineData(-1920, 0)]
    [InlineData(0, -1080)]
    public void RestoreLocation_PreservesOffsetsOnRearrangedMonitors(int left, int top)
    {
        var saved = new SearchDialogPosition("secondary", 120, 80, 96);
        var working = new Rectangle(left, top, 1920, 1040);

        Assert.Equal(new Point(left + 120, top + 80),
            saved.RestoreLocation(working, new Size(1120, 740), 96));
    }

    [Theory]
    [InlineData(96, 100, 80)]
    [InlineData(144, 150, 120)]
    [InlineData(192, 200, 160)]
    [InlineData(240, 250, 200)]
    public void RestoreLocation_AdjustsOffsetsToCurrentDpi(int dpi, int x, int y)
    {
        var saved = new SearchDialogPosition("secondary", 200, 160, 192);

        Assert.Equal(new Point(-3840 + x, 40 + y), saved.RestoreLocation(
            new Rectangle(-3840, 40, 3840, 2120), new Size(1600, 1200), dpi));
    }

    [Theory]
    [InlineData(-500, -500, 0, 0)]
    [InlineData(1800, 1000, 320, 100)]
    [InlineData(int.MaxValue, int.MaxValue, 320, 100)]
    [InlineData(int.MinValue, int.MinValue, 0, 0)]
    public void RestoreLocation_ClampsToSmallerWorkArea(int x, int y, int expectedX, int expectedY)
    {
        var working = new Rectangle(-1280, 40, 1280, 760);
        var saved = new SearchDialogPosition("secondary", x, y, 96);

        Assert.Equal(new Point(working.Left + expectedX, working.Top + expectedY),
            saved.RestoreLocation(working, new Size(960, 660), 240));
    }

    [Fact]
    public void RestoreLocation_KeepsTitleBarVisibleForOversizedWindow()
    {
        var saved = new SearchDialogPosition("secondary", 100, 100, 96);
        var working = new Rectangle(-1280, 40, 1280, 760);

        Assert.Equal(working.Location, saved.RestoreLocation(working, new Size(1920, 1080), 96));
    }

    [Fact]
    public void OlderSettings_HaveNoSavedSearchPosition()
    {
        Assert.Null(JsonSerializer.Deserialize<AppSettings>("{}")!.SearchDialogPosition);
    }
}

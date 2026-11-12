namespace MultiExplorer.Tests;

public sealed class MainWindowPlacementTests
{
    [Theory]
    [InlineData(2560, 0, 2800, 150)]
    [InlineData(-1920, 0, -1800, 150)]
    [InlineData(0, -1080, 120, -1000)]
    public void RestoresSavedPositionOnSecondaryMonitors(
        int screenX, int screenY, int windowX, int windowY)
    {
        var workingArea = new Rectangle(screenX, screenY, 1920, 1040);
        var saved = new Rectangle(windowX, windowY, 1400, 800);

        Assert.Equal(saved, MainWindowPlacement.FitToWorkingArea(
            saved, workingArea, new Size(1200, 600)));
    }

    [Fact]
    public void DisconnectedMonitor_MovesWindowFullyOntoAvailableScreen()
    {
        var restored = MainWindowPlacement.FitToWorkingArea(
            new Rectangle(2800, 150, 1400, 800),
            new Rectangle(0, 0, 1920, 1040), new Size(1200, 600));

        Assert.Equal(new Rectangle(520, 150, 1400, 800), restored);
    }

    [Fact]
    public void SmallerResolution_ResizesAndRepositionsWithinWorkingArea()
    {
        var restored = MainWindowPlacement.FitToWorkingArea(
            new Rectangle(4000, 500, 1600, 1200),
            new Rectangle(2560, 0, 1280, 984), new Size(1200, 600));

        Assert.Equal(new Rectangle(2560, 0, 1280, 984), restored);
    }

    [Fact]
    public void TaskbarAtTop_KeepsTitleBarBelowTaskbar()
    {
        var restored = MainWindowPlacement.FitToWorkingArea(
            new Rectangle(2560, 0, 1400, 800),
            new Rectangle(2560, 48, 1920, 1032), new Size(1200, 600));

        Assert.Equal(new Rectangle(2560, 48, 1400, 800), restored);
    }

    [Fact]
    public void ScreenSmallerThanMinimum_KeepsTitleBarReachableWithoutThrowing()
    {
        var restored = MainWindowPlacement.FitToWorkingArea(
            new Rectangle(2800, 150, 1400, 800),
            new Rectangle(0, 0, 1024, 560), new Size(1200, 600));

        Assert.Equal(new Rectangle(0, 0, 1200, 600), restored);
    }

    [Fact]
    public void FirstRun_CentresDefaultSizeInWorkingArea()
    {
        var restored = MainWindowPlacement.FitToWorkingArea(
            null, new Rectangle(0, 40, 2000, 1000), new Size(1200, 600));

        Assert.Equal(new Rectangle(200, 140, 1600, 800), restored);
    }
}

using System.Text.Json;

namespace MultiExplorer.Tests;

public sealed class ExplorerContentLayoutTests
{
    [Theory]
    [InlineData(96, 180, 32, 1, 2)]
    [InlineData(144, 270, 48, 2, 3)]
    [InlineData(192, 360, 64, 2, 4)]
    [InlineData(240, 450, 80, 3, 5)]
    public void Resizing_PreservesAllNativeInsetsWhileBrowserCatchesUp(
        int dpi, int left, int top, int right, int bottom)
    {
        var nativeSize = new Size(1000 * dpi / 96, 800 * dpi / 96);
        Rectangle native = Rectangle.FromLTRB(left, top, nativeSize.Width - right, nativeSize.Height - bottom);
        foreach (Size target in new[] { new Size(1500, 900), new Size(700, 500) })
        {
            Rectangle resized = ExplorerContentLayout.ResizeFileViewBounds(native, nativeSize, target);
            Assert.Equal(left, resized.Left);
            Assert.Equal(top, resized.Top);
            Assert.Equal(target.Width - right, resized.Right);
            Assert.Equal(target.Height - bottom, resized.Bottom);
        }
    }

    [Fact]
    public void Resizing_ToZeroOrNarrowViewportDoesNotProduceNegativeDimensions()
    {
        var native = new Rectangle(180, 32, 819, 766);
        Assert.Equal(Rectangle.Empty,
            ExplorerContentLayout.ResizeFileViewBounds(native, new(1000, 800), Size.Empty));
        Assert.Equal(new Rectangle(100, 20, 0, 0),
            ExplorerContentLayout.ResizeFileViewBounds(native, new(1000, 800), new(100, 20)));
    }

    [Theory]
    [InlineData(96, 200, 32)]
    [InlineData(144, 300, 48)]
    [InlineData(192, 400, 64)]
    [InlineData(240, 500, 80)]
    public void SavedLayout_ReservesNavigationAtCurrentDpi(int dpi, int left, int top)
    {
        var layout = ExplorerContentLayout.FromFileViewBounds(new(300, 48, 600, 600), 144);
        Rectangle bounds = layout.GetFileViewBounds(new(1200, 900), dpi, true);
        Assert.Equal(new Rectangle(left, top, 1200 - left, 900 - top), bounds);
        Assert.Equal(new Rectangle(0, 0, 1200, 900),
            layout.GetFileViewBounds(new(1200, 900), dpi, false));
    }

    [Theory]
    [InlineData(int.MaxValue, int.MaxValue)]
    [InlineData(-1, -1)]
    [InlineData(300, 40)]
    public void InvalidSettingsAndNarrowPanes_KeepFileAreaVisible(int width, int height)
    {
        Rectangle bounds = new ExplorerContentLayout(width, height)
            .GetFileViewBounds(new(100, 80), 240, true);
        Assert.InRange(bounds.Left, 0, 50);
        Assert.InRange(bounds.Top, 0, 40);
        Assert.Equal(100, bounds.Right);
        Assert.Equal(80, bounds.Bottom);
    }

    [Fact]
    public void Settings_RoundTripIndependentPaneLayoutsAndAcceptOlderFiles()
    {
        var settings = new AppSettings
        {
            LeftExplorerContentLayout = new(220, 32),
            RightExplorerContentLayout = new(280, 40),
        };
        AppSettings restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        Assert.Equal(settings.LeftExplorerContentLayout, restored.LeftExplorerContentLayout);
        Assert.Equal(settings.RightExplorerContentLayout, restored.RightExplorerContentLayout);
        Assert.Null(JsonSerializer.Deserialize<AppSettings>("{}")!.LeftExplorerContentLayout);
    }
}

namespace MultiExplorer.Tests;

public class AppSettingsTests
{
    [Fact]
    public void SmoothScrollingDefaultsOnAndPreservesExplicitOff()
    {
        Assert.True(new AppSettings().SmoothScrollingEnabled);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}")!.SmoothScrollingEnabled);
        var settings = new AppSettings { SmoothScrollingEnabled = false };
        string json = System.Text.Json.JsonSerializer.Serialize(settings);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!.SmoothScrollingEnabled);
    }

    [Fact]
    public void FastLocalCopy_IsEnabledForNewAndLegacySettings()
    {
        Assert.True(new AppSettings().UseFastLocalCopy);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}")!.UseFastLocalCopy);
    }

    [Fact]
    public void CompressedDestinationFastCopyDefaultsOnAndPreservesExplicitOff()
    {
        Assert.True(new AppSettings().UseFastCopyForCompressedDestinations);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}")!.UseFastCopyForCompressedDestinations);
        var settings = new AppSettings { UseFastCopyForCompressedDestinations = false };
        string json = System.Text.Json.JsonSerializer.Serialize(settings);
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!;
        Assert.True(restored.UseFastLocalCopy);
        Assert.False(restored.UseFastCopyForCompressedDestinations);
    }

    [Fact]
    public void DefaultHotkey_IsWinShiftE()
    {
        var settings = new AppSettings();
        Assert.Equal(NativeMethods.MOD_WIN | NativeMethods.MOD_SHIFT,
                     settings.ShowWindowModifiers);
        Assert.Equal(NativeMethods.VK_E, settings.ShowWindowVk);
    }

    [Fact]
    public void DefaultMinimizeToTray_IsTrue()
    {
        var settings = new AppSettings();
        Assert.True(settings.MinimizeToTray);
    }

    [Fact]
    public void DefaultQuickLookEnabled_IsFalse()
    {
        var settings = new AppSettings();
        Assert.False(settings.QuickLookEnabled);
    }

    [Fact]
    public void DefaultStartWithWindows_IsFalse()
    {
        Assert.False(new AppSettings().StartWithWindows);
    }

    [Fact]
    public void DefaultDeleteConfirmation_IsEnabled()
    {
        Assert.True(new AppSettings().ConfirmFileAndFolderDeletions);
    }

    [Fact]
    public void DefaultApplicationTheme_IsLight()
    {
        Assert.Equal("Light", new AppSettings().ApplicationTheme);
    }

    [Fact]
    public void DefaultPreviewPaneWidths_UseTheProductDefault()
    {
        var settings = new AppSettings();

        Assert.Equal(AppSettings.DefaultPreviewPaneWidth, settings.LeftPreviewPaneWidth);
        Assert.Equal(AppSettings.DefaultPreviewPaneWidth, settings.RightPreviewPaneWidth);
    }

    [Fact]
    public void DefaultPathHistories_AreEmptyAndIndependent()
    {
        var settings = new AppSettings();
        Assert.Empty(settings.LeftPathHistory);
        Assert.Empty(settings.RightPathHistory);
        Assert.NotSame(settings.LeftPathHistory, settings.RightPathHistory);
    }
}

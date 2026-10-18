using System.IO;
using System.Text.Json;

namespace MultiExplorer.Tests;

public class SettingsManagerTests : IDisposable
{
    private readonly string _tempFile;

    public SettingsManagerTests()
    {
        _tempFile = Path.GetTempFileName();
    }

    public void Dispose()
    {
        if (File.Exists(_tempFile)) File.Delete(_tempFile);
    }

    [Fact]
    public void RoundTrip_PreservesAllFields()
    {
        var original = new AppSettings
        {
            WindowX              = 100,
            WindowY              = 200,
            WindowWidth          = 1280,
            WindowHeight         = 800,
            WindowState          = "Maximized",
            SplitterDistance     = 640,
            SplitterRatio        = 0.5,
            SplitterPositionVersion = AppSettings.CurrentSplitterPositionVersion,
            LeftPanelPath        = @"C:\Foo",
            RightPanelPath       = @"D:\Bar",
            LeftActiveTabIndex   = 2,
            RightActiveTabIndex  = 1,
            MaximumTabsPerPane   = 75,
            LeftPreviewPaneWidth = 360,
            RightPreviewPaneWidth = 440,
            LeftDetailsColumnOrder = ["Name", "Size", "Type", "DateModified"],
            RightDetailsColumnOrder = ["DateModified", "Name", "Type", "Size"],
            MinimizeToTray       = false,
            StartWithWindows     = true,
            ConfirmFileAndFolderDeletions = false,
            OpenExplorerWhenTabDroppedOutside = true,
            QuickLookEnabled     = false,
            ApplicationTheme     = "Dark",
            ShowWindowModifiers  = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
            ShowWindowVk         = 0x48, // H
        };

        string json = JsonSerializer.Serialize(original);
        File.WriteAllText(_tempFile, json);
        var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_tempFile))!;

        Assert.Equal(original.WindowX,             loaded.WindowX);
        Assert.Equal(original.WindowY,             loaded.WindowY);
        Assert.Equal(original.WindowWidth,         loaded.WindowWidth);
        Assert.Equal(original.WindowHeight,        loaded.WindowHeight);
        Assert.Equal(original.WindowState,         loaded.WindowState);
        Assert.Equal(original.SplitterDistance,    loaded.SplitterDistance);
        Assert.Equal(original.SplitterRatio,       loaded.SplitterRatio);
        Assert.Equal(original.SplitterPositionVersion, loaded.SplitterPositionVersion);
        Assert.Equal(original.LeftPanelPath,       loaded.LeftPanelPath);
        Assert.Equal(original.RightPanelPath,      loaded.RightPanelPath);
        Assert.Equal(original.LeftActiveTabIndex,  loaded.LeftActiveTabIndex);
        Assert.Equal(original.RightActiveTabIndex, loaded.RightActiveTabIndex);
        Assert.Equal(original.MaximumTabsPerPane, loaded.MaximumTabsPerPane);
        Assert.Equal(original.LeftPreviewPaneWidth, loaded.LeftPreviewPaneWidth);
        Assert.Equal(original.RightPreviewPaneWidth, loaded.RightPreviewPaneWidth);
        Assert.Equal(original.LeftDetailsColumnOrder, loaded.LeftDetailsColumnOrder);
        Assert.Equal(original.RightDetailsColumnOrder, loaded.RightDetailsColumnOrder);
        Assert.Equal(original.MinimizeToTray,      loaded.MinimizeToTray);
        Assert.Equal(original.StartWithWindows,    loaded.StartWithWindows);
        Assert.Equal(original.ConfirmFileAndFolderDeletions,
            loaded.ConfirmFileAndFolderDeletions);
        Assert.Equal(original.OpenExplorerWhenTabDroppedOutside,
            loaded.OpenExplorerWhenTabDroppedOutside);
        Assert.Equal(original.QuickLookEnabled,    loaded.QuickLookEnabled);
        Assert.Equal(original.ApplicationTheme,    loaded.ApplicationTheme);
        Assert.Equal(original.ShowWindowModifiers, loaded.ShowWindowModifiers);
        Assert.Equal(original.ShowWindowVk,        loaded.ShowWindowVk);
    }

    [Fact]
    public void LegacyManagedDetailsSetting_IsIgnoredAndNotSavedAgain()
    {
        const string legacyJson = """
            { "UseManagedDetailsView": false, "LeftPanelPath": "C:\\Legacy" }
            """;

        AppSettings loaded = JsonSerializer.Deserialize<AppSettings>(legacyJson)!;
        string currentJson = JsonSerializer.Serialize(loaded);

        Assert.Equal(@"C:\Legacy", loaded.LeftPanelPath);
        Assert.DoesNotContain("UseManagedDetailsView", currentJson);
    }

    [Fact]
    public void ExistingSettings_DefaultTabDropOptionToDisabled()
    {
        AppSettings loaded = JsonSerializer.Deserialize<AppSettings>("{}")!;

        Assert.False(loaded.OpenExplorerWhenTabDroppedOutside);
    }

    [Theory]
    [InlineData("{}", 10)]
    [InlineData("{\"MaximumTabsPerPane\":0}", 1)]
    [InlineData("{\"MaximumTabsPerPane\":-5}", 1)]
    [InlineData("{\"MaximumTabsPerPane\":1}", 1)]
    [InlineData("{\"MaximumTabsPerPane\":25}", 25)]
    [InlineData("{\"MaximumTabsPerPane\":100}", 100)]
    [InlineData("{\"MaximumTabsPerPane\":101}", 100)]
    public void MaximumTabs_DefaultsAndClampsSavedValues(string json, int expected)
    {
        AppSettings settings = JsonSerializer.Deserialize<AppSettings>(json)!;
        Assert.Equal(expected, settings.MaximumTabsPerPane);
    }

    [Fact]
    public void OlderSettings_RestoreActiveTabsFromTheirSavedPaths()
    {
        const string legacyJson = """
            {
              "LeftPanelTabs": ["C:\\One", "C:\\Two"],
              "RightPanelTabs": ["D:\\One", "D:\\Two", "D:\\Three"],
              "LeftPanelPath": "C:\\Two",
              "RightPanelPath": "D:\\Three"
            }
            """;
        AppSettings loaded = JsonSerializer.Deserialize<AppSettings>(legacyJson)!;

        Assert.Null(loaded.LeftActiveTabIndex);
        Assert.Null(loaded.RightActiveTabIndex);
        Assert.Equal(1, MainForm.ResolveSavedActiveTabIndex(
            loaded.LeftPanelTabs, loaded.LeftActiveTabIndex, loaded.LeftPanelPath));
        Assert.Equal(2, MainForm.ResolveSavedActiveTabIndex(
            loaded.RightPanelTabs, loaded.RightActiveTabIndex, loaded.RightPanelPath));
        Assert.Equal(0, MainForm.ResolveSavedActiveTabIndex(
            loaded.LeftPanelTabs, 0, loaded.LeftPanelPath));
    }

    [Fact]
    public void LegacyDefaultHotkey_IsUpdatedToWinShiftE()
    {
        var settings = new AppSettings
        {
            ShowWindowModifiers = NativeMethods.MOD_WIN
                | NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
            ShowWindowVk = NativeMethods.VK_M,
        };

        SettingsManager.UpgradeLegacyDefaultHotkey(settings);

        Assert.Equal(NativeMethods.MOD_WIN | NativeMethods.MOD_SHIFT,
            settings.ShowWindowModifiers);
        Assert.Equal(NativeMethods.VK_E, settings.ShowWindowVk);
    }

    [Fact]
    public void LegacyDefaultHotkeyMigration_PreservesCustomHotkey()
    {
        var settings = new AppSettings
        {
            ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
            ShowWindowVk = 0x48,
        };

        SettingsManager.UpgradeLegacyDefaultHotkey(settings);

        Assert.Equal(NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
            settings.ShowWindowModifiers);
        Assert.Equal(0x48, settings.ShowWindowVk);
    }

    [Fact]
    public void WriteAtomically_ReplacesExistingSettingsWithoutLeavingTemporaryFiles()
    {
        string testDirectory = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.Settings.Tests", Guid.NewGuid().ToString("N"));
        string settingsPath = Path.Combine(testDirectory, "settings.json");
        Directory.CreateDirectory(testDirectory);
        File.WriteAllText(settingsPath, "{\"version\":1}");

        try
        {
            SettingsManager.WriteAtomically(settingsPath, "{\"version\":2}");

            Assert.Equal("{\"version\":2}", File.ReadAllText(settingsPath));
            Assert.Empty(Directory.EnumerateFiles(testDirectory, "settings.json.*.tmp"));
        }
        finally
        {
            if (Directory.Exists(testDirectory)) Directory.Delete(testDirectory, recursive: true);
        }
    }
}

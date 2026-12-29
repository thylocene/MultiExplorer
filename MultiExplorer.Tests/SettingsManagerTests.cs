using System.IO;
using System.Text.Json;

namespace MultiExplorer.Tests;

public class SettingsManagerTests : IDisposable
{
    [Theory]
    [InlineData("RecoverCorruptOpticalFiles")]
    [InlineData("RecoverCorruptOpticalFilesV2")]
    public void RemovedRecoverySettingsAreIgnoredWithoutResettingOtherSettings(string removedSetting)
    {
        var values = new Dictionary<string, object?>
        {
            [removedSetting] = true,
            [nameof(AppSettings.UseFastLocalCopy)] = false,
            [nameof(AppSettings.WindowWidth)] = 1420,
            [nameof(AppSettings.LeftPanelTabs)] = new[] { @"C:\saved-tab" },
        };
        AppSettings settings = SettingsManager.Deserialize(JsonSerializer.Serialize(values));
        Assert.False(settings.UseFastLocalCopy);
        Assert.Equal(1420, settings.WindowWidth);
        Assert.Equal(new[] { @"C:\saved-tab" }, settings.LeftPanelTabs);
        using JsonDocument saved = JsonDocument.Parse(JsonSerializer.Serialize(settings));
        Assert.False(saved.RootElement.TryGetProperty(removedSetting, out _));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void NullSavedTabListsUseEmptyCollectionsWithoutResettingOtherSettings(bool nullLeft, bool nullRight)
    {
        var values = new Dictionary<string, object?>
        {
            [nameof(AppSettings.LeftPanelTabs)] = nullLeft ? null : new[] { @"C:\left-tab" },
            [nameof(AppSettings.RightPanelTabs)] = nullRight ? null : new[] { @"C:\right-tab" },
            [nameof(AppSettings.LeftPanelPath)] = @"C:\saved-left",
            [nameof(AppSettings.RightPanelPath)] = @"C:\saved-right",
            [nameof(AppSettings.WindowWidth)] = 1420,
            [nameof(AppSettings.MinimizeToTray)] = false,
        };
        AppSettings settings = SettingsManager.Deserialize(JsonSerializer.Serialize(values));
        Assert.Equal(nullLeft ? [] : new[] { @"C:\left-tab" }, settings.LeftPanelTabs);
        Assert.Equal(nullRight ? [] : new[] { @"C:\right-tab" }, settings.RightPanelTabs);
        Assert.NotSame(settings.LeftPanelTabs, settings.RightPanelTabs);
        Assert.Equal(@"C:\saved-left", settings.LeftPanelPath);
        Assert.Equal(@"C:\saved-right", settings.RightPanelPath);
        Assert.Equal(1420, settings.WindowWidth);
        Assert.False(settings.MinimizeToTray);
        using JsonDocument saved = JsonDocument.Parse(JsonSerializer.Serialize(settings));
        Assert.Equal(JsonValueKind.Array, saved.RootElement.GetProperty(nameof(AppSettings.LeftPanelTabs)).ValueKind);
        Assert.Equal(JsonValueKind.Array, saved.RootElement.GetProperty(nameof(AppSettings.RightPanelTabs)).ValueKind);
    }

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
            ShowStartupNotification = false,
            ConfirmFileAndFolderDeletions = false,
            OpenExplorerWhenTabDroppedOutside = true,
            QuickLookEnabled     = false,
            UseFastLocalCopy     = false,
            UseFastCopyForCompressedDestinations = false,
            ArchiveAppendDateTime = false,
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
        Assert.Equal(original.ShowStartupNotification, loaded.ShowStartupNotification);
        Assert.Equal(original.ConfirmFileAndFolderDeletions,
            loaded.ConfirmFileAndFolderDeletions);
        Assert.Equal(original.OpenExplorerWhenTabDroppedOutside,
            loaded.OpenExplorerWhenTabDroppedOutside);
        Assert.Equal(original.QuickLookEnabled,    loaded.QuickLookEnabled);
        Assert.Equal(original.UseFastLocalCopy, loaded.UseFastLocalCopy);
        Assert.Equal(original.UseFastCopyForCompressedDestinations, loaded.UseFastCopyForCompressedDestinations);
        Assert.Equal(original.ArchiveAppendDateTime, loaded.ArchiveAppendDateTime);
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
    public void ExistingSettings_PreserveDefaultsForNewOptions()
    {
        AppSettings loaded = JsonSerializer.Deserialize<AppSettings>("{}")!;

        Assert.False(loaded.OpenExplorerWhenTabDroppedOutside);
        Assert.True(loaded.ShowStartupNotification);
        Assert.True(loaded.ArchiveAppendDateTime);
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
    public void SavedLegacyHotkey_RemainsSelectedAfterLoading()
    {
        var settings = new AppSettings
        {
            ShowWindowModifiers = NativeMethods.MOD_WIN
                | NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
            ShowWindowVk = NativeMethods.VK_M,
        };

        settings = SettingsManager.Deserialize(JsonSerializer.Serialize(settings));

        Assert.Equal(NativeMethods.MOD_WIN | NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
            settings.ShowWindowModifiers);
        Assert.Equal(NativeMethods.VK_M, settings.ShowWindowVk);
    }

    [Fact]
    public void SavedCustomHotkey_RemainsSelectedAfterLoading()
    {
        var settings = new AppSettings
        {
            ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
            ShowWindowVk = 0x48,
        };

        settings = SettingsManager.Deserialize(JsonSerializer.Serialize(settings));

        Assert.Equal(NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
            settings.ShowWindowModifiers);
        Assert.Equal(0x48, settings.ShowWindowVk);
    }

    [Fact]
    public void MissingHotkey_UsesWinShiftE()
    {
        AppSettings settings = SettingsManager.Deserialize("{}");
        Assert.Equal(NativeMethods.MOD_WIN | NativeMethods.MOD_SHIFT, settings.ShowWindowModifiers);
        Assert.Equal(NativeMethods.VK_E, settings.ShowWindowVk);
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

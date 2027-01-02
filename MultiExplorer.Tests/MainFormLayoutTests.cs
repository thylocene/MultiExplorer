namespace MultiExplorer.Tests;

public class MainFormLayoutTests
{
    [Theory]
    [InlineData(0x0100, Keys.D1, CommandBar.Cmd.FocusLeftPane)]
    [InlineData(0x0104, Keys.D1, CommandBar.Cmd.FocusLeftPane)]
    [InlineData(0x0100, Keys.D2, CommandBar.Cmd.FocusRightPane)]
    [InlineData(0x0104, Keys.D2, CommandBar.Cmd.FocusRightPane)]
    public void GetApplicationShortcut_MapsPaneFocus(int message, Keys key, CommandBar.Cmd expected)
    {
        Assert.Equal(expected, MainForm.GetApplicationShortcut(message, (IntPtr)key, Keys.Alt));
    }

    [Theory]
    [InlineData(Keys.None)]
    [InlineData(Keys.Control)]
    [InlineData(Keys.Alt | Keys.Shift)]
    [InlineData(Keys.Alt | Keys.Control)]
    public void GetApplicationShortcut_PaneFocusRequiresOnlyAlt(Keys modifiers)
    {
        Assert.Null(MainForm.GetApplicationShortcut(0x0104, (IntPtr)Keys.D1, modifiers));
        Assert.Null(MainForm.GetApplicationShortcut(0x0104, (IntPtr)Keys.D2, modifiers));
        Assert.Null(MainForm.GetApplicationShortcut(0x0105, (IntPtr)Keys.D1, Keys.Alt));
    }

    [Fact]
    public void GetApplicationShortcut_MapsF1WithoutModifiers()
    {
        Assert.Equal(CommandBar.Cmd.Help,
            MainForm.GetApplicationShortcut(0x0100, (IntPtr)Keys.F1, Keys.None));
    }

    [Fact]
    public void GetApplicationShortcut_MapsF5WithoutModifiers()
    {
        Assert.Equal(CommandBar.Cmd.Refresh,
            MainForm.GetApplicationShortcut(0x0100, (IntPtr)Keys.F5, Keys.None));
    }

    [Fact]
    public void GetApplicationShortcut_MapsF4ToAddressEditor()
    {
        Assert.Equal(CommandBar.Cmd.EditAddressBar,
            MainForm.GetApplicationShortcut(0x0100, (IntPtr)Keys.F4, Keys.None));
    }

    [Theory]
    [InlineData(0x0100)]
    [InlineData(0x0104)]
    public void GetApplicationShortcut_MapsAltEnterToProperties(int message)
    {
        Assert.Equal(CommandBar.Cmd.Properties,
            MainForm.GetApplicationShortcut(message, (IntPtr)Keys.Return, Keys.Alt));
    }

    [Fact]
    public void GetApplicationShortcut_LeavesAltShiftEnterForTheFileList()
    {
        Assert.Null(MainForm.GetApplicationShortcut(
            0x0104, (IntPtr)Keys.Return, Keys.Alt | Keys.Shift));
    }

    [Theory]
    [InlineData((int)Keys.B, CommandBar.Cmd.ShowNavPane)]
    [InlineData((int)Keys.D, CommandBar.Cmd.SelectNone)]
    [InlineData((int)Keys.I, CommandBar.Cmd.InvertSelection)]
    [InlineData(0x4F, CommandBar.Cmd.FolderOptions)]
    [InlineData(0x4C, CommandBar.Cmd.ViewLog)]
    [InlineData(0x50, CommandBar.Cmd.TogglePreviewPane)]
    [InlineData(0x51, CommandBar.Cmd.Exit)]
    [InlineData((int)Keys.Oemcomma, CommandBar.Cmd.Settings)]
    [InlineData(0x4E, CommandBar.Cmd.NewTab)]
    [InlineData(0x54, CommandBar.Cmd.NewTab)]
    [InlineData((int)Keys.W, CommandBar.Cmd.CloseTab)]
    [InlineData((int)Keys.M, CommandBar.Cmd.EqualizePanes)]
    public void GetApplicationShortcut_MapsSupportedCtrlKeys(
        int virtualKey, CommandBar.Cmd expected)
    {
        Assert.Equal(expected,
            MainForm.GetApplicationShortcut(0x0100, (IntPtr)virtualKey, Keys.Control));
    }

    [Fact]
    public void GetApplicationShortcut_LeavesCtrlShiftBUnmapped()
    {
        // One navigation pane serves both explorers; Ctrl+B toggles it.
        Assert.Null(MainForm.GetApplicationShortcut(0x0100, (IntPtr)Keys.B,
                Keys.Control | Keys.Shift));
        Assert.Null(MainForm.GetApplicationShortcut(0x0101, (IntPtr)Keys.B,
            Keys.Control | Keys.Shift));
    }

    [Fact]
    public void GetApplicationShortcut_MapsCtrlShiftNToNewFolder()
    {
        Assert.Equal(CommandBar.Cmd.NewFolder,
            MainForm.GetApplicationShortcut(
                0x0100,
                (IntPtr)Keys.N,
                Keys.Control | Keys.Shift));
    }

    [Fact]
    public void GetApplicationShortcut_MapsCtrlShiftPToPictureMode()
    {
        Assert.Equal(CommandBar.Cmd.ViewPictures,
            MainForm.GetApplicationShortcut(
                0x0100,
                (IntPtr)Keys.P,
                Keys.Control | Keys.Shift));
    }

    [Theory]
    [InlineData(Keys.D1, CommandBar.Cmd.ViewExtraLargeIcons)]
    [InlineData(Keys.D2, CommandBar.Cmd.ViewIcons)]
    [InlineData(Keys.D3, CommandBar.Cmd.ViewMediumIcons)]
    [InlineData(Keys.D4, CommandBar.Cmd.ViewSmallIcons)]
    [InlineData(Keys.D5, CommandBar.Cmd.ViewList)]
    [InlineData(Keys.D6, CommandBar.Cmd.ViewDetails)]
    [InlineData(Keys.D7, CommandBar.Cmd.ViewTiles)]
    [InlineData(Keys.D8, CommandBar.Cmd.ViewContent)]
    public void GetApplicationShortcut_MapsViewModeShortcuts(Keys key, CommandBar.Cmd command)
    {
        Assert.Equal(command,
            MainForm.GetApplicationShortcut(
                0x0100,
                (IntPtr)key,
                Keys.Control | Keys.Shift));
    }

    [Fact]
    public void GetApplicationShortcut_MapsCtrlShiftCToCopyPaths()
    {
        Assert.Equal(CommandBar.Cmd.CopyPaths,
            MainForm.GetApplicationShortcut(
                0x0100,
                (IntPtr)Keys.C,
                Keys.Control | Keys.Shift));
    }

    [Theory]
    [InlineData(0x43, CommandBar.Cmd.CopyToOtherPane)]
    [InlineData(0x4D, CommandBar.Cmd.MoveToOtherPane)]
    public void GetApplicationShortcut_MapsAltTransfersFromSystemKeyMessages(
        int virtualKey, CommandBar.Cmd expected)
    {
        Assert.Equal(expected, MainForm.GetApplicationShortcut(
            0x0104, (IntPtr)virtualKey, Keys.Alt));
    }

    [Theory]
    [InlineData((int)Keys.B, Keys.None)]
    [InlineData((int)Keys.B, Keys.Control | Keys.Shift | Keys.Alt)]
    [InlineData((int)Keys.B, Keys.Control | Keys.Alt)]
    [InlineData((int)Keys.D, Keys.Control | Keys.Shift)]
    [InlineData((int)Keys.I, Keys.Control | Keys.Shift)]
    [InlineData(0x4F, Keys.Control | Keys.Shift)]
    [InlineData((int)Keys.Oemcomma, Keys.Control | Keys.Shift)]
    [InlineData(0x4C, Keys.Alt)]
    [InlineData(0x48, Keys.Control)]
    [InlineData((int)Keys.F1, Keys.Control)]
    [InlineData((int)Keys.F1, Keys.Shift)]
    [InlineData((int)Keys.F5, Keys.Control)]
    [InlineData((int)Keys.F5, Keys.Shift)]
    [InlineData((int)Keys.F4, Keys.Control)]
    [InlineData((int)Keys.Down, Keys.Alt)]
    [InlineData((int)Keys.M, Keys.Control | Keys.Shift)]
    [InlineData((int)Keys.M, Keys.Control | Keys.Alt)]
    public void GetApplicationShortcut_RejectsOtherCombinations(
        int virtualKey, Keys modifiers)
    {
        Assert.Null(MainForm.GetApplicationShortcut(
            0x0100, (IntPtr)virtualKey, modifiers));
    }

    [Theory]
    [InlineData(0x0100, 0x51, Keys.Control, true)]
    [InlineData(0x0100, 0x51, Keys.Control | Keys.Shift, false)]
    [InlineData(0x0100, 0x51, Keys.Control | Keys.Alt, false)]
    [InlineData(0x0100, 0x50, Keys.Control, false)]
    [InlineData(0x0101, 0x51, Keys.Control, false)]
    public void GetApplicationShortcut_ExitsOnlyForCtrlQ(
        int message, int virtualKey, Keys modifiers, bool expected)
    {
        Assert.Equal(expected,
            MainForm.GetApplicationShortcut(message, (IntPtr)virtualKey, modifiers) == CommandBar.Cmd.Exit);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ShouldShowMainWindowForGlobalHotkey_UsesTrayState(
        bool isInSystemTray, bool expected)
    {
        Assert.Equal(expected,
            MainForm.ShouldShowMainWindowForGlobalHotkey(isInSystemTray));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(1213)]
    public void CanLayoutExpandedPanels_RejectsTransientMinimizedWidths(int layoutWidth)
    {
        Assert.False(MainForm.CanLayoutExpandedPanels(layoutWidth));
    }

    [Fact]
    public void CanLayoutExpandedPanels_AcceptsMinimumUsableWidth()
    {
        Assert.True(MainForm.CanLayoutExpandedPanels(1214));
    }

    [Theory]
    [InlineData(600, 1600, 600)]
    [InlineData(50, 1600, 600)]
    [InlineData(1500, 1600, 986)]
    [InlineData(50, 1200, 593)]
    public void ConstrainSplitterLeft_KeepsBothPanelsUsable(
        int splitterLeft, int layoutWidth, int expected)
    {
        Assert.Equal(expected, MainForm.ConstrainSplitterLeft(splitterLeft, layoutWidth));
    }

    [Theory]
    [InlineData(0.5, 1200, 593)]
    [InlineData(0.25, 1200, 593)]
    [InlineData(0.5, 800, 393)]
    public void SplitterLeftFromRatio_PreservesRelativePosition(
        double ratio, int layoutWidth, int expected)
    {
        Assert.Equal(expected, MainForm.SplitterLeftFromRatio(ratio, layoutWidth));
    }

    [Theory]
    [InlineData(0.01, 800, 393)]
    [InlineData(0.99, 800, 393)]
    public void SplitterLeftFromRatio_KeepsBothPanelsUsable(
        double ratio, int layoutWidth, int expected)
    {
        Assert.Equal(expected, MainForm.SplitterLeftFromRatio(ratio, layoutWidth));
    }

    [Fact]
    public void CalculateSplitterRatio_UsesWidthExcludingSplitterBar()
    {
        Assert.Equal(0.5, MainForm.CalculateSplitterRatio(593, 1200), precision: 3);
    }

    [Theory]
    [InlineData(1000, 2500, MainForm.ActiveRefreshIntervalMilliseconds)]
    [InlineData(2499, 2500, MainForm.ActiveRefreshIntervalMilliseconds)]
    [InlineData(2500, 2500, MainForm.IdleRefreshIntervalMilliseconds)]
    [InlineData(3000, 2500, MainForm.IdleRefreshIntervalMilliseconds)]
    public void GetPathPollInterval_UsesFastWindowThenIdleWatchdog(
        long now, long fastRefreshUntil, int expected)
    {
        Assert.Equal(expected,
            MainForm.GetPathPollInterval(now, fastRefreshUntil));
    }
}

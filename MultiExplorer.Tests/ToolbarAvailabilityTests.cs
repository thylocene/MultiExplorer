using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ToolbarAvailabilityTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(@"C:\", true, false)]
    [InlineData(@"C:\Windows", true, true)]
    [InlineData(@"\\server", false, false)]
    [InlineData(@"\\", false, false)]
    [InlineData(@"\\server\share", true, false)]
    [InlineData(@"\\server\share\folder", true, true)]
    [InlineData("shell:MyComputerFolder", false, false)]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", false, false)]
    [InlineData("", false, false)]
    public void FolderCommands_RespectLocation(string path, bool fileSystem, bool hasParent)
    {
        Assert.Equal(fileSystem, PaneCommandState.IsFileSystemLocation(path));
        Assert.Equal(hasParent, PaneCommandState.HasParentFolder(path));
    }

    [Fact]
    public void UnavailableFolder_DisablesFileOperationsButAllowsRecovery()
    {
        var selection = new ShellSelectionSnapshot(@"\\server\share\folder", 2, 1,
            [@"\\server\share\folder\file.txt"], SelectionCapabilities.All);
        var state = new PaneCommandState(false, true, true, true, selection, true);
        Assert.False(state.CanOpen);
        foreach (CommandBar.Cmd command in new[] { CommandBar.Cmd.Cut, CommandBar.Cmd.Copy,
                     CommandBar.Cmd.CopyPaths, CommandBar.Cmd.Rename, CommandBar.Cmd.Delete,
                     CommandBar.Cmd.Paste, CommandBar.Cmd.NewFolder, CommandBar.Cmd.SelectAll })
            Assert.False(state.IsEnabled(command), command.ToString());
        Assert.True(state.IsEnabled(CommandBar.Cmd.Refresh));
        Assert.True(state.IsEnabled(CommandBar.Cmd.GoToParent));
        Assert.True(state.IsEnabled(CommandBar.Cmd.Help));
    }

    [Fact]
    public void VirtualSelection_UsesShellCapabilitiesWithoutInventingFilePaths()
    {
        var selection = new ShellSelectionSnapshot("shell:MyComputerFolder", 3, 1,
            [], SelectionCapabilities.Properties);
        var state = new PaneCommandState(true, true, false, false, selection, true);
        Assert.True(state.CanOpen);
        Assert.True(state.IsEnabled(CommandBar.Cmd.Properties));
        foreach (CommandBar.Cmd command in new[] { CommandBar.Cmd.Copy, CommandBar.Cmd.Cut,
                     CommandBar.Cmd.CopyPaths, CommandBar.Cmd.Rename, CommandBar.Cmd.Delete,
                     CommandBar.Cmd.Paste, CommandBar.Cmd.NewFolder })
            Assert.False(state.IsEnabled(command), command.ToString());
    }

    [Fact]
    public async Task Toolbars_FollowPaneSelectionClipboardFiltersAndNativeViews()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.Toolbar.");
        Directory.CreateDirectory(Path.Combine(folder.FullName, "empty"));
        string firstFile = Path.Combine(folder.FullName, "first.txt");
        await File.WriteAllTextAsync(firstFile, "one");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "second.txt"), "two");
        try
        {
            await RunFormAsync(folder.FullName, async form =>
            {
                IDataObject? originalClipboard = Clipboard.GetDataObject();
                try
                {
                    Clipboard.SetText("Toolbar availability test");
                    PanelView left = GetField<PanelView>(form, "_leftPanel");
                    PanelView right = GetField<PanelView>(form, "_rightPanel");
                    await WaitUntilAsync(() => GetField<bool>(form, "_explorerPanelsLaunched")
                        && !left.IsInitialLoading && !right.IsInitialLoading);
                    left.ExecuteCommand(CommandBar.Cmd.ViewDetails);
                    right.ExecuteCommand(CommandBar.Cmd.ViewDetails);
                    var files = GetField<ManagedDetailsListView>(left, "_managedDetailsListView");
                    var rightFiles = GetField<ManagedDetailsListView>(right, "_managedDetailsListView");
                    var bar = GetField<CommandBar>(left, "_commandBar");
                    var rightBar = GetField<CommandBar>(right, "_commandBar");
                    var band = GetField<ExplorerCommandBand>(left, "_explorerCommandBand");
                    var organize = band.Items.OfType<ToolStripDropDownButton>().Single();
                    ToolStripItem Menu(string text) => organize.DropDownItems.Cast<ToolStripItem>()
                        .Single(item => item.Text == text);
                    await WaitUntilAsync(() => files.Visible && files.Items.Count == 3
                        && rightFiles.Visible && rightFiles.Items.Count == 3);
                    left.ExecuteCommand(CommandBar.Cmd.SelectNone);
                    right.ExecuteCommand(CommandBar.Cmd.SelectNone);
                    await WaitUntilAsync(() => !Button(bar, "Copy (Ctrl+C)").Enabled);
                    Assert.False(Button(bar, "Paste (Ctrl+V)").Enabled);
                    Assert.False(Button(band, "Open selected item").Enabled);
                    Assert.False(Menu("Properties").Enabled);
                    Assert.True(Menu("Select all").Enabled);
                    Assert.True(Button(band, "Create a new folder").Enabled);
                    CommandBar.Cmd? issued = null;
                    bar.CommandIssued += (_, cmd) => issued = cmd;
                    Button(bar, "Delete (Del)").PerformClick();
                    Assert.Null(issued);

                    files.Items.Cast<ListViewItem>().Single(item =>
                        string.Equals(item.Tag as string, firstFile, StringComparison.OrdinalIgnoreCase))
                        .Selected = true;
                    await WaitUntilAsync(() => Button(bar, "Copy (Ctrl+C)").Enabled);
                    Assert.True(Button(bar, "Rename (F2)").Enabled);
                    Assert.True(Button(bar, "Delete (Del)").Enabled);
                    Assert.True(Button(band, "Open selected item").Enabled);
                    Assert.True(Menu("Cut").Enabled);
                    Assert.True(Menu("Properties").Enabled);
                    Assert.False(Button(rightBar, "Copy (Ctrl+C)").Enabled);

                    // A clipboard update enables Paste in both panes without polling.
                    Button(bar, "Copy (Ctrl+C)").PerformClick();
                    await WaitUntilAsync(() => Button(bar, "Paste (Ctrl+V)").Enabled
                        && Button(rightBar, "Paste (Ctrl+V)").Enabled && Menu("Paste").Enabled);
                    Assert.Equal(firstFile, Assert.Single(Clipboard.GetFileDropList().Cast<string>()));
                    left.ExecuteCommand(CommandBar.Cmd.SelectAll);
                    await WaitUntilAsync(() => !Button(bar, "Rename (F2)").Enabled);
                    Assert.True(Button(bar, "Copy (Ctrl+C)").Enabled);
                    Assert.False(Menu("Select all").Enabled);
                    Assert.True(Menu("Select none").Enabled);

                    var filter = GetField<TextBox>(left, "_filterTextBox");
                    var filtered = GetField<ListView>(left, "_filterListView");
                    filter.Text = "first";
                    await WaitUntilAsync(() => filtered.Visible && filtered.Items.Count == 1);
                    await WaitUntilAsync(() => !Button(bar, "Copy (Ctrl+C)").Enabled);
                    filtered.Items[0].Selected = true;
                    await WaitUntilAsync(() => Button(bar, "Copy (Ctrl+C)").Enabled);
                    Button(bar, "Copy (Ctrl+C)").PerformClick();
                    Assert.Equal(firstFile, Assert.Single(Clipboard.GetFileDropList().Cast<string>()));
                    Button(bar, "Copy as path (Ctrl+Shift+C)").PerformClick();
                    Assert.Equal(firstFile, Clipboard.GetText());
                    await WaitUntilAsync(() => !Button(bar, "Paste (Ctrl+V)").Enabled
                        && !Button(rightBar, "Paste (Ctrl+V)").Enabled);
                    filter.Text = "missing item";
                    await WaitUntilAsync(() => filtered.Items.Count == 0);
                    Assert.False(Button(bar, "Copy (Ctrl+C)").Enabled);
                    Assert.False(Menu("Select all").Enabled);

                    filter.Text = string.Empty;
                    left.ExecuteCommand(CommandBar.Cmd.ViewIcons);
                    ExplorerHost host = left.GetTabHost(0);
                    await WaitUntilAsync(() => !files.Visible && !filtered.Visible
                        && host.TryGetFileViewBounds(out _));
                    host.SelectNone();
                    host.InvertSelection();
                    try
                    {
                        await WaitUntilAsync(() => host.GetCommandSelectionSnapshot().Count == 3
                            && Button(bar, "Copy (Ctrl+C)").Enabled);
                    }
                    catch (OperationCanceledException)
                    {
                        throw new InvalidOperationException($"Native selection: {host.GetCommandSelectionSnapshot()}; "
                            + $"Copy enabled: {Button(bar, "Copy (Ctrl+C)").Enabled}");
                    }
                    Assert.True(Button(bar, "Delete (Del)").Enabled);
                    Assert.False(Button(bar, "Rename (F2)").Enabled);
                    host.SelectNone();
                    await WaitUntilAsync(() => !Button(bar, "Copy (Ctrl+C)").Enabled);
                    Assert.False(Button(band, "Open selected item").Enabled);

                    left.ExecuteCommand(CommandBar.Cmd.NewTab);
                    left.NavigateTo(Path.Combine(folder.FullName, "empty"));
                    // Shell folder templates can inherit the Icons mode selected
                    // above. Request Details explicitly before checking the
                    // managed list; a new folder does not guarantee that mode.
                    await WaitUntilAsync(() => left.ActiveTabIndex == 1
                        && left.GetTabHost(1).TryGetFileViewBounds(out _));
                    left.ExecuteCommand(CommandBar.Cmd.ViewDetails);
                    try
                    {
                        await WaitUntilAsync(() => left.ActiveTabIndex == 1 && files.Visible
                            && files.HasCompletedLoad(Path.Combine(folder.FullName, "empty")));
                    }
                    catch (OperationCanceledException ex)
                    {
                        throw new InvalidOperationException($"Empty-tab state: active={left.ActiveTabIndex}, "
                            + $"host={left.ActiveHost?.GetCurrentPath()}, visible={files.Visible}, "
                            + $"folder={GetField<string>(files, "_folderPath")}, "
                            + $"completed={GetField<string>(files, "_completedLoadPath")}, "
                            + $"suppressed={GetField<bool>(left, "_managedDetailsOverlaySuppressed")}, "
                            + $"mode={left.ActiveHost?.CurrentViewMode}.", ex);
                    }
                    Assert.False(Button(bar, "Copy (Ctrl+C)").Enabled);
                    Assert.False(Menu("Select all").Enabled);
                    Assert.True(Button(band, "Create a new folder").Enabled);
                }
                finally
                {
                    if (originalClipboard is null) Clipboard.Clear();
                    else Clipboard.SetDataObject(originalClipboard, copy: true);
                    ClipboardCutState.Clear();
                }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(ApplicationTheme.Light)]
    [InlineData(ApplicationTheme.Dark)]
    public async Task DisabledIcons_AreDimmedInBothThemes(ApplicationTheme theme)
    {
        await RunStaAsync(() =>
        {
            ApplicationTheme original = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(theme);
                using var bar = new CommandBar();
                bar.ApplyTheme();
                ToolStripItem copy = Button(bar, "Copy (Ctrl+C)");
                using var enabled = DrawIcon(bar, copy, true);
                using var disabled = DrawIcon(bar, copy, false);
                double enabledContrast = Contrast(enabled, ThemeManager.NavigationSurface);
                double disabledContrast = Contrast(disabled, ThemeManager.NavigationSurface);
                Assert.True(enabledContrast > 0);
                Assert.InRange(disabledContrast / enabledContrast, 0.25, 0.45);
            }
            finally { ThemeManager.SetCurrent(original); }
        });
    }

    private static Bitmap DrawIcon(CommandBar bar, ToolStripItem item, bool enabled)
    {
        item.Enabled = enabled;
        var bitmap = new Bitmap(32, 32);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.Clear(ThemeManager.NavigationSurface);
        bar.Renderer.DrawItemImage(new ToolStripItemImageRenderEventArgs(
            graphics, item, new Rectangle(4, 4, 24, 24)));
        return bitmap;
    }

    private static double Contrast(Bitmap bitmap, Color background)
    {
        double result = 0;
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
            {
                Color pixel = bitmap.GetPixel(x, y);
                result += Math.Abs(pixel.R - background.R)
                    + Math.Abs(pixel.G - background.G) + Math.Abs(pixel.B - background.B);
            }
        return result;
    }

    private static ToolStripItem Button(ToolStrip strip, string tooltip) =>
        strip.Items.Cast<ToolStripItem>().Single(item => item.ToolTipText == tooltip);

    private static async Task RunFormAsync(string folder, Func<MainForm, Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings
                {
                    LeftPanelPath = folder, RightPanelPath = folder,
                    LeftPanelTabs = [folder], RightPanelTabs = [folder],
                    WindowWidth = 1280, WindowHeight = 720, MinimizeToTray = false,
                    ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    ShowWindowVk = (int)Keys.F23,
                };
                using var form = new MainForm(settings, startInSystemTray: false, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask,
                    saveSettings: static _ => { });
                form.Location = new(-32000, -32000);
                form.Shown += async (_, _) =>
                {
                    try { await action(form); completed.TrySetResult(); }
                    catch (Exception ex) { completed.TrySetException(ex); }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { completed.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completed.Task.WaitAsync(TimeSpan.FromSeconds(80)); }
        finally { await exited.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition()) await Task.Delay(25, timeout.Token);
    }

    private static Task RunStaAsync(Action action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completed.TrySetResult(); }
            catch (Exception ex) { completed.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task;
    }

    private static T GetField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, PrivateInstance)!.GetValue(instance)!;
}

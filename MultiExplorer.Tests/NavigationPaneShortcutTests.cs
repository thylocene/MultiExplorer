using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class NavigationPaneShortcutTests
{
    [Fact]
    public async Task CtrlB_TogglesTheSharedNavigationPaneFromManagedAndNativeControls()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.NavigationShortcut.").FullName;
        await File.WriteAllTextAsync(Path.Combine(root, "example.txt"), "navigation shortcuts");
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings
                {
                    LeftPanelPath = root, RightPanelPath = root,
                    LeftPanelTabs = [root], RightPanelTabs = [root],
                    WindowWidth = 1280, WindowHeight = 720, MinimizeToTray = false,
                    FileViewer = "Disabled",
                };
                using var form = new MainForm(settings, false, null,
                    synchronizeStartupRegistration: () => Task.CompletedTask, saveSettings: _ => { });
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        PanelView left = Field<PanelView>(form, "_leftPanel");
                        PanelView right = Field<PanelView>(form, "_rightPanel");
                        await UntilAsync(() => Field<bool>(form, "_explorerPanelsLaunched")
                            && !left.IsInitialLoading && !right.IsInitialLoading);
                        ExplorerHost leftHost = left.ActiveHost!;
                        ExplorerHost rightHost = right.ActiveHost!;
                        SharedNavigationTree tree = Field<SharedNavigationTree>(form, "_navigationTree");
                        ToolStripMenuItem leftMenu = NavigationMenu(left);
                        ToolStripMenuItem rightMenu = NavigationMenu(right);
                        foreach (ToolStripMenuItem menu in new[] { leftMenu, rightMenu })
                        {
                            Assert.Equal("Ctrl+B", menu.ShortcutKeyDisplayString);
                            Assert.DoesNotContain("Ctrl+Shift+B", menu.ToolTipText);
                            Assert.Equal("Show", menu.OwnerItem!.Text);
                        }
                        // The browsers never show their own trees; one shared pane serves both.
                        Assert.False(leftHost.IsNavPaneVisible);
                        Assert.False(rightHost.IsNavPaneVisible);
                        AssertNavigationState(left, right, tree, true);

                        left.ExecuteCommand(CommandBar.Cmd.FocusLeftPane);
                        SendCtrlB(form, left.Handle);
                        AssertNavigationState(left, right, tree, false);
                        SendCtrlB(form, left.Handle);
                        AssertNavigationState(left, right, tree, true);

                        // Ctrl+B from the right explorer's native view toggles the same pane.
                        right.ExecuteCommand(CommandBar.Cmd.ViewIcons);
                        right.ExecuteCommand(CommandBar.Cmd.FocusRightPane);
                        await SendNativeCtrlBAsync(rightHost);
                        await UntilAsync(() => !tree.Visible);
                        AssertNavigationState(left, right, tree, false);
                        await SendNativeCtrlBAsync(rightHost);
                        await UntilAsync(() => tree.Visible);
                        AssertNavigationState(left, right, tree, true);

                        // Either pane's menu item toggles the shared pane.
                        rightMenu.PerformClick();
                        AssertNavigationState(left, right, tree, false);
                        leftMenu.PerformClick();
                        AssertNavigationState(left, right, tree, true);

                        // Ctrl+Shift+B no longer has a meaning with a single pane.
                        left.ExecuteCommand(CommandBar.Cmd.FocusLeftPane);
                        SendCtrlB(form, left.Handle, both: true, expectHandled: false);
                        AssertNavigationState(left, right, tree, true);
                        Assert.Equal(root, left.CurrentPath());
                        Assert.Equal(root, right.CurrentPath());

                        form.Enabled = false;
                        SendCtrlB(form, left.Handle);
                        AssertNavigationState(left, right, tree, true);
                        form.Enabled = true;
                        completed.TrySetResult();
                    }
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
        try { await completed.Task.WaitAsync(TimeSpan.FromSeconds(90)); }
        finally
        {
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SharedNavigationPane_FollowsAndOpensFoldersInTheActiveExplorer()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.SharedNavigation.").FullName;
        string leftFolder = Directory.CreateDirectory(Path.Combine(root, "Left")).FullName;
        // The tree lists the Windows folder, but not the hidden AppData folder
        // that holds the temporary left folder: that leaves the nearest listed
        // ancestor, the user profile, highlighted.
        string rightFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string leftTreeFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string target = Directory.CreateDirectory(Path.Combine(root, "Target")).FullName;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings
                {
                    LeftPanelPath = leftFolder, RightPanelPath = rightFolder,
                    LeftPanelTabs = [leftFolder], RightPanelTabs = [rightFolder],
                    WindowWidth = 1280, WindowHeight = 720, MinimizeToTray = false,
                    FileViewer = "Disabled",
                };
                using var form = new MainForm(settings, false, null,
                    synchronizeStartupRegistration: () => Task.CompletedTask, saveSettings: _ => { });
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        PanelView left = Field<PanelView>(form, "_leftPanel");
                        PanelView right = Field<PanelView>(form, "_rightPanel");
                        SharedNavigationTree tree = Field<SharedNavigationTree>(form, "_navigationTree");
                        await UntilAsync(() => Field<bool>(form, "_explorerPanelsLaunched")
                            && !left.IsInitialLoading && !right.IsInitialLoading);

                        // The pane sits inside the left explorer, beside its content.
                        Assert.Same(left, tree.Parent);
                        Control content = Field<Control>(left, "_content");
                        Assert.True(tree.Visible);
                        Assert.Equal(tree.Right, content.Left);

                        right.ExecuteCommand(CommandBar.Cmd.FocusRightPane);
                        await UntilAsync(() => SamePath(tree.DisplayedPath, rightFolder));
                        await UntilNativeSelectionAsync(tree, rightFolder);
                        left.ExecuteCommand(CommandBar.Cmd.FocusLeftPane);
                        await UntilAsync(() => SamePath(tree.DisplayedPath, leftFolder));
                        await UntilNativeSelectionAsync(tree, leftTreeFolder);
                        right.ExecuteCommand(CommandBar.Cmd.FocusRightPane);
                        await UntilNativeSelectionAsync(tree, rightFolder);

                        // A folder chosen in the tree opens in the active explorer only.
                        right.ExecuteCommand(CommandBar.Cmd.FocusRightPane);
                        await UntilAsync(() => SamePath(tree.DisplayedPath, rightFolder));
                        typeof(MainForm).GetMethod("OnNavigationTreeFolderInvoked",
                                BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(form, [tree, target]);
                        await UntilAsync(() => string.Equals(right.CurrentPath(), target,
                            StringComparison.OrdinalIgnoreCase));
                        await UntilAsync(() => tree.DisplayedPath is { } shown
                            && string.Equals(shown, target, StringComparison.OrdinalIgnoreCase));
                        Assert.True(SamePath(left.CurrentPath(), leftFolder));

                        left.ExecuteCommand(CommandBar.Cmd.FocusLeftPane);
                        await UntilAsync(() => SamePath(tree.DisplayedPath, leftFolder));
                        completed.TrySetResult();
                    }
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
        try { await completed.Task.WaitAsync(TimeSpan.FromSeconds(90)); }
        finally
        {
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(0x04u, 0x1u, true)]   // left click on the label
    [InlineData(0x02u, 0x1u, true)]   // left click on the icon
    [InlineData(0x10u, 0x1u, false)]  // expand button
    [InlineData(0x04u, 0x5u, false)]  // double click
    [InlineData(0x04u, 0x3u, false)]  // right click
    [InlineData(0x01u, 0x1u, false)]  // empty space
    public void SharedNavigationPane_OpensFoldersOnlyForSingleLeftClicksOnItems(
        uint hitTest, uint clickType, bool expected) =>
        Assert.Equal(expected, SharedNavigationTree.ShouldInvokeOnClick(hitTest, clickType));

    private static bool SamePath(string? actual, string expected) =>
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    private static async Task UntilNativeSelectionAsync(SharedNavigationTree tree, string expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string? selected = null;
        try
        {
            while (!string.Equals(selected = await tree.GetNativeSelectedPathAsync(timeout.Token),
                       expected, StringComparison.OrdinalIgnoreCase))
                await Task.Delay(50, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException(
                $"The navigation tree selected '{selected ?? "<none>"}' instead of '{expected}'.");
        }
    }

    private static async Task SendNativeCtrlBAsync(ExplorerHost host, bool both = false)
    {
        // Retired browser HWNDs can remain attached briefly while their STA shuts
        // down. Wait for the replacement before queuing work to its input pump.
        await UntilAsync(() => IsBrowserReady(host));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await Field<BrowserThread>(host, "_browserThread").InvokeAsync(
            () => SendCtrlB(host, host.Handle, both), timeout.Token);
    }

    private static void SendCtrlB(IMessageFilter filter, nint window, bool both = false,
        bool expectHandled = true)
    {
        byte[] original = new byte[256];
        Assert.True(NativeMethods.GetKeyboardState(original));
        try
        {
            byte[] keyboard = new byte[256];
            keyboard[(int)Keys.ControlKey] = 0x80;
            if (both) keyboard[(int)Keys.ShiftKey] = 0x80;
            Assert.True(NativeMethods.SetKeyboardState(keyboard));
            Message message = Message.Create(window, 0x0100, (nint)Keys.B, 0);
            Assert.Equal(expectHandled, filter.PreFilterMessage(ref message));
        }
        finally { NativeMethods.SetKeyboardState(original); }
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition()) await Task.Delay(25, timeout.Token);
    }

    private static bool IsBrowserReady(ExplorerHost host) =>
        Field<BrowserThread?>(host, "_retiringBrowserThread") is null
        && Field<Task>(host, "_browserTeardown").IsCompleted
        && host.TryGetResponsiveFileViewBounds(out _);

    private static ToolStripMenuItem NavigationMenu(PanelView panel) =>
        Field<ToolStripMenuItem>(Field<CommandBar>(panel, "_commandBar"), "_miNavPane");

    private static void AssertNavigationState(PanelView left, PanelView right,
        SharedNavigationTree tree, bool visible)
    {
        Assert.Equal(visible, tree.Visible);
        Assert.Equal(visible, NavigationMenu(left).Checked);
        Assert.Equal(visible, NavigationMenu(right).Checked);
    }
    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
}

using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class NavigationPaneShortcutTests
{
    [Fact]
    public async Task CtrlB_TogglesActivePaneAndCtrlShiftB_TogglesBothFromManagedAndNativeControls()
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
                        ToolStripMenuItem leftMenu = NavigationMenu(left);
                        ToolStripMenuItem rightMenu = NavigationMenu(right);
                        foreach (ToolStripMenuItem menu in new[] { leftMenu, rightMenu })
                        {
                            Assert.Equal("Ctrl+B", menu.ShortcutKeyDisplayString);
                            Assert.Contains("Ctrl+Shift+B", menu.ToolTipText);
                            Assert.Equal("Show", menu.OwnerItem!.Text);
                        }
                        AssertNavigationState(left, right, true, true);

                        left.ExecuteCommand(CommandBar.Cmd.FocusLeftPane);
                        SendCtrlB(form, left.Handle);
                        AssertNavigationState(left, right, false, true);
                        await UntilAsync(() => IsBrowserReady(leftHost));
                        left.ExecuteCommand(CommandBar.Cmd.FocusLeftPane);
                        SendCtrlB(form, left.Handle);
                        AssertNavigationState(left, right, true, true);
                        await UntilAsync(() => IsBrowserReady(leftHost));

                        right.ExecuteCommand(CommandBar.Cmd.ViewIcons);
                        right.ExecuteCommand(CommandBar.Cmd.FocusRightPane);
                        await SendNativeCtrlBAsync(rightHost);
                        await UntilAsync(() => !rightHost.IsNavPaneVisible);
                        AssertNavigationState(left, right, true, false);
                        await SendNativeCtrlBAsync(rightHost);
                        await UntilAsync(() => rightHost.IsNavPaneVisible);
                        AssertNavigationState(left, right, true, true);
                        await UntilAsync(() => IsBrowserReady(leftHost) && IsBrowserReady(rightHost));

                        // The per-pane menu keeps its click action and checkmark.
                        leftMenu.PerformClick();
                        AssertNavigationState(left, right, false, true);
                        await UntilAsync(() => IsBrowserReady(leftHost));
                        leftMenu.PerformClick();
                        AssertNavigationState(left, right, true, true);
                        await UntilAsync(() => IsBrowserReady(leftHost));

                        left.ExecuteCommand(CommandBar.Cmd.FocusLeftPane);
                        SendCtrlB(form, left.Handle, both: true);
                        AssertNavigationState(left, right, false, false);
                        await UntilAsync(() => IsBrowserReady(leftHost) && IsBrowserReady(rightHost));
                        await SendNativeCtrlBAsync(rightHost, both: true);
                        await UntilAsync(() => leftHost.IsNavPaneVisible && rightHost.IsNavPaneVisible);
                        AssertNavigationState(left, right, true, true);
                        await UntilAsync(() => IsBrowserReady(leftHost) && IsBrowserReady(rightHost));

                        // A mixed state must become fully hidden, rather than swapping sides.
                        rightMenu.PerformClick();
                        await UntilAsync(() => IsBrowserReady(rightHost));
                        AssertNavigationState(left, right, true, false);
                        await SendNativeCtrlBAsync(leftHost, both: true);
                        await UntilAsync(() => !leftHost.IsNavPaneVisible && !rightHost.IsNavPaneVisible);
                        AssertNavigationState(left, right, false, false);
                        await SendNativeCtrlBAsync(leftHost, both: true);
                        await UntilAsync(() => leftHost.IsNavPaneVisible && rightHost.IsNavPaneVisible);
                        AssertNavigationState(left, right, true, true);
                        await UntilAsync(() => IsBrowserReady(leftHost) && IsBrowserReady(rightHost));
                        Assert.Equal(root, left.CurrentPath());
                        Assert.Equal(root, right.CurrentPath());

                        form.Enabled = false;
                        SendCtrlB(form, left.Handle);
                        SendCtrlB(form, left.Handle, both: true);
                        AssertNavigationState(left, right, true, true);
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

    private static async Task SendNativeCtrlBAsync(ExplorerHost host, bool both = false)
    {
        // Retired browser HWNDs can remain attached briefly while their STA shuts
        // down. Wait for the replacement before queuing work to its input pump.
        await UntilAsync(() => IsBrowserReady(host));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await Field<BrowserThread>(host, "_browserThread").InvokeAsync(
            () => SendCtrlB(host, host.Handle, both), timeout.Token);
    }

    private static void SendCtrlB(IMessageFilter filter, nint window, bool both = false)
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
            Assert.True(filter.PreFilterMessage(ref message));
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
        bool leftVisible, bool rightVisible)
    {
        Assert.Equal(leftVisible, left.ActiveHost!.IsNavPaneVisible);
        Assert.Equal(rightVisible, right.ActiveHost!.IsNavPaneVisible);
        Assert.Equal(leftVisible, NavigationMenu(left).Checked);
        Assert.Equal(rightVisible, NavigationMenu(right).Checked);
    }

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
}

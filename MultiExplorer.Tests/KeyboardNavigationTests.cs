using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class KeyboardNavigationTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false, "blank")]
    [InlineData(false, "button")]
    [InlineData(false, "disabled")]
    [InlineData(false, "menu")]
    [InlineData(true, "blank")]
    [InlineData(true, "button")]
    [InlineData(true, "disabled")]
    [InlineData(true, "menu")]
    public async Task Toolbar_MouseClickActivatesItsPaneBeforeRunningCommands(
        bool folderBand, string target)
    {
        await RunStaAsync(() =>
        {
            using Form form = CreateForm();
            form.ClientSize = new(1200, 800);
            using var first = new PanelView { Bounds = new(0, 0, 1180, 380) };
            using var second = new PanelView { Bounds = new(0, 400, 1180, 380) };
            form.Controls.AddRange([first, second]);
            PanelView? activePane = null;
            first.FocusReceived += (_, _) => activePane = first;
            second.FocusReceived += (_, _) => activePane = second;
            form.Show();

            // Exercise both directions, including a click after the toolbar has
            // previously owned focus. No native browser or file operation is needed.
            foreach ((PanelView source, PanelView destination) in
                new[] { (first, second), (second, first) })
            {
                GetField<TabBar>(source, "_tabBar").Focus();
                Assert.Same(source, activePane);
                KeyboardToolStrip bar = folderBand
                    ? GetField<ExplorerCommandBand>(destination, "_explorerCommandBand")
                    : GetField<CommandBar>(destination, "_commandBar");
                bar.Visible = true;
                if (folderBand) bar.SetBounds(0, 0, 1160, 46);
                bar.PerformLayout();

                bool commandIssued = false;
                EventHandler<CommandBar.Cmd> onCommand = (_, _) =>
                {
                    Assert.Same(destination, activePane);
                    commandIssued = true;
                };
                if (bar is CommandBar commands) commands.CommandIssued += onCommand;
                else ((ExplorerCommandBand)bar).CommandIssued += onCommand;

                ToolStripDropDownButton? menu = null;
                bool menuOpened = false;
                Point point;
                if (target == "blank")
                {
                    point = Enumerable.Range(bar.Width / 2, bar.Width / 2)
                        .Select(x => new Point(x, bar.Height / 2))
                        .First(p => bar.GetItemAt(p) is null);
                }
                else
                {
                    ToolStripItem item;
                    if (target == "menu")
                    {
                        menu = bar.Items.OfType<ToolStripDropDownButton>().First();
                        menu.DropDownOpening += (_, _) =>
                        {
                            Assert.Same(destination, activePane);
                            menuOpened = true;
                        };
                        item = menu;
                    }
                    else
                    {
                        item = bar.Items.Cast<ToolStripItem>().Single(candidate =>
                            candidate.ToolTipText == (folderBand
                                ? "Create a new folder" : "Refresh current folder (F5)"));
                        item.Enabled = target != "disabled";
                    }
                    Assert.True(item.Visible);
                    point = new(item.Bounds.Left + item.Width / 2,
                        item.Bounds.Top + item.Height / 2);
                }

                nint position = (point.Y << 16) | (point.X & 0xffff);
                try
                {
                    NativeMethods.SendMessageI(bar.Handle, 0x0201, 1, position); // WM_LBUTTONDOWN
                    Assert.Same(destination, activePane);
                    NativeMethods.SendMessageI(bar.Handle, 0x0202, 0, position); // WM_LBUTTONUP
                    Assert.Same(destination, activePane);
                    Assert.Equal(target == "button", commandIssued);
                    Assert.Equal(target == "menu", menuOpened);
                    if (menu is not null) Assert.True(menu.DropDown.Visible);
                    else Assert.True(bar.Focused);
                }
                finally
                {
                    menu?.HideDropDown();
                }
            }
        });
    }

    [Theory]
    [InlineData(false, 1100)]
    [InlineData(false, 260)]
    [InlineData(true, 1100)]
    [InlineData(true, 180)]
    public async Task Toolbar_TabVisitsButtonsAndLeavesAtBothEnds(bool folderBand, int width)
    {
        await RunStaAsync(() =>
        {
            using Form form = CreateForm();
            using KeyboardToolStrip bar = folderBand ? new ExplorerCommandBand() : new CommandBar();
            bar.Dock = DockStyle.None;
            bar.SetBounds(0, 40, width, 46);
            bar.TabIndex = 1;
            var before = new TextBox { TabIndex = 0, Top = 0 };
            var after = new TextBox { TabIndex = 2, Top = 100 };
            form.Controls.AddRange([before, bar, after]);
            form.Show();
            bar.PerformLayout();
            ToolStripItem[] items = bar.Items.Cast<ToolStripItem>()
                .Append(bar.OverflowButton)
                .Where(item => item.Visible && item.Enabled && item.CanSelect
                    && (item.Placement == ToolStripItemPlacement.Main || item == bar.OverflowButton))
                .OrderBy(item => item.Bounds.Left).ToArray();
            Assert.NotEmpty(items);
            before.Focus();
            ProcessKey(before, Keys.Tab);
            Assert.True(bar.Focused);
            foreach (ToolStripItem item in items)
            {
                Assert.True(item.Selected, $"Expected Tab focus on {item.Text} / {item.ToolTipText}");
                ProcessKey(bar, Keys.Tab);
            }
            Assert.True(after.Focused);
            ProcessKey(after, Keys.Tab | Keys.Shift);
            Assert.True(bar.Focused);
            foreach (ToolStripItem item in items.Reverse())
            {
                Assert.True(item.Selected, $"Expected Shift+Tab focus on {item.Text} / {item.ToolTipText}");
                ProcessKey(bar, Keys.Tab | Keys.Shift);
            }
            Assert.True(before.Focused);
        });
    }

    [Fact]
    public async Task Toolbar_SkipsDisabledAndHiddenButtons_AndEnterInvokesCommand()
    {
        await RunStaAsync(() =>
        {
            using Form form = CreateForm();
            using var bar = new CommandBar { Dock = DockStyle.Top, Width = 1100 };
            form.Controls.Add(bar);
            form.Show();
            ToolStripItem[] buttons = bar.Items.Cast<ToolStripItem>().Where(item => item.CanSelect).ToArray();
            buttons[0].Enabled = false;
            buttons[1].Visible = false;
            CommandBar.Cmd? command = null;
            bar.CommandIssued += (_, value) => command = value;
            form.SelectNextControl(null, true, true, true, true);
            Assert.True(buttons[2].Selected);
            ProcessKey(bar, Keys.Enter);
            Assert.Equal(CommandBar.Cmd.CopyPaths, command);
        });
    }

    [Fact]
    public async Task Pane_TabOrderMatchesHeaders_AndMovesToNextPane()
    {
        await RunStaAsync(() =>
        {
            using Form form = CreateForm();
            using var left = new PanelView { Bounds = new(0, 0, 560, 380), TabIndex = 0 };
            using var right = new PanelView { Bounds = new(570, 0, 560, 380), TabIndex = 1 };
            form.Controls.AddRange([left, right]);
            form.Show();
            TabBar tabs = GetField<TabBar>(left, "_tabBar");
            PathBar address = GetField<PathBar>(left, "_pathBar");
            CommandBar commands = GetField<CommandBar>(left, "_commandBar");
            TabBar rightTabs = GetField<TabBar>(right, "_tabBar");
            tabs.Focus();
            ProcessKey(tabs, Keys.Tab);
            Assert.True(address.ContainsFocus);
            ProcessKey(address, Keys.Tab);
            Assert.True(commands.Focused);
            for (int count = 0; commands.Focused && count < 30; count++)
                ProcessKey(commands, Keys.Tab);
            Assert.True(rightTabs.Focused, $"Focus: {Control.FromHandle(NativeMethods.GetFocus())?.GetType().Name}, "
                + $"{Control.FromHandle(NativeMethods.GetFocus())?.AccessibleName}");
            ProcessKey(rightTabs, Keys.Tab | Keys.Shift);
            Assert.True(commands.Focused);
        });
    }

    [Fact]
    public async Task TabBar_KeyboardCanSelectCloseAndAddTabs()
    {
        await RunStaAsync(() =>
        {
            using Form form = CreateForm();
            using var tabs = new TabBar { Dock = DockStyle.Top };
            tabs.SetTabs(["First", "Second"], ["First", "Second"], 0);
            form.Controls.Add(tabs);
            form.Show();
            tabs.Focus();
            int selected = -1, closed = -1, added = 0;
            tabs.TabSelected += (_, value) => selected = value;
            tabs.TabCloseRequested += (_, value) => closed = value;
            tabs.AddTabRequested += (_, _) => added++;
            ProcessKey(tabs, Keys.Right);
            ProcessKey(tabs, Keys.Enter);
            Assert.Equal(1, selected);
            ProcessKey(tabs, Keys.Delete);
            Assert.Equal(1, closed);
            ProcessKey(tabs, Keys.End);
            ProcessKey(tabs, Keys.Space);
            Assert.Equal(1, added);
        });
    }

    [Fact]
    public async Task AddressAndFilter_ClearButtonsAreReachableAndTabCanLeave()
    {
        await RunStaAsync(() =>
        {
            using Form form = CreateForm();
            using var pane = new PanelView { Bounds = new(0, 0, 1100, 340), TabIndex = 0 };
            var after = new TextBox { Top = 360, TabIndex = 1 };
            form.Controls.AddRange([pane, after]);
            form.Show();
            var address = GetField<PathBar>(pane, "_pathBar");
            var commands = GetField<CommandBar>(pane, "_commandBar");
            address.EditAddress();
            var editor = GetField<TextBox>(address, "_editor");
            var clearAddress = GetField<Button>(address, "_historyButton");
            ProcessKey(editor, Keys.Tab);
            Assert.True(clearAddress.Focused);
            Application.DoEvents();
            Assert.True(editor.Visible);
            ProcessKey(clearAddress, Keys.Tab);
            Assert.True(commands.Focused);
            Application.DoEvents();
            Assert.False(editor.Visible);

            GetField<Panel>(pane, "_filterBar").Visible = true;
            var filter = GetField<TextBox>(pane, "_filterTextBox");
            var clearFilter = GetField<RoundedButton>(pane, "_clearBtn");
            filter.Focus();
            ProcessKey(filter, Keys.Tab);
            Assert.True(clearFilter.Focused);
            ProcessKey(clearFilter, Keys.Tab);
            Assert.True(after.Focused);
            ProcessKey(after, Keys.Tab | Keys.Shift);
            Assert.True(clearFilter.Focused);
            ProcessKey(clearFilter, Keys.Tab | Keys.Shift);
            Assert.True(filter.Focused);
        });
    }

    private static Form CreateForm() => new()
    {
        StartPosition = FormStartPosition.Manual,
        Location = new(-20000, -20000),
        ClientSize = new(1200, 400),
        ShowInTaskbar = false,
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativePane_TabCrossesBrowserThreadAndLeavesFileView(bool managedDetails)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.Keyboard.");
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using Form form = CreateForm();
                form.ClientSize = new(1200, 650);
                using var pane = new PanelView { Bounds = new(0, 0, 1100, 600), TabIndex = 0 };
                var after = new TextBox { Top = 610, TabIndex = 1 };
                form.Controls.AddRange([pane, after]);
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        pane.Launch([folder.FullName]);
                        ExplorerHost host = GetField<List<ExplorerHost>>(pane, "_hosts")[0];
                        await WaitUntilAsync(() => host.TryGetFileViewBounds(out _));
                        pane.ExecuteCommand(managedDetails ? CommandBar.Cmd.ViewDetails : CommandBar.Cmd.ViewIcons);
                        if (!host.IsNavPaneVisible) pane.ExecuteCommand(CommandBar.Cmd.ShowNavPane);
                        var details = GetField<ManagedDetailsListView>(pane, "_managedDetailsListView");
                        var band = GetField<ExplorerCommandBand>(pane, "_explorerCommandBand");
                        await WaitUntilAsync(() => band.Visible && details.Visible == managedDetails);

                        band.Focus();
                        Assert.True(form.SelectNextControl(band, true, true, true, true));
                        await WaitUntilAsync(() => IsNativeClassFocused("SysTreeView32"));
                        IntPtr tree = NativeMethods.GetFocus();

                        // Post a real key to the native STA, exercising BrowserMessageHook.
                        Assert.True(NativeMethods.PostMessage(tree, 0x0100, (IntPtr)Keys.Tab, IntPtr.Zero));
                        await WaitUntilAsync(() => managedDetails ? details.Focused
                            : NativeMethods.GetFocus() != tree && host.ContainsFocus);
                        if (managedDetails)
                        {
                            ProcessKey(details, Keys.Tab | Keys.Shift);
                            await WaitUntilAsync(() => IsNativeClassFocused("SysTreeView32"));
                            Assert.True(NativeMethods.PostMessage(tree, 0x0100, (IntPtr)Keys.Tab, IntPtr.Zero));
                            await WaitUntilAsync(() => details.Focused);
                            ProcessKey(details, Keys.Tab);
                        }
                        else
                        {
                            Assert.True(NativeMethods.PostMessage(NativeMethods.GetFocus(), 0x0100,
                                (IntPtr)Keys.Tab, IntPtr.Zero));
                        }
                        await WaitUntilAsync(() => after.Focused);
                        ProcessKey(after, Keys.Tab | Keys.Shift);
                        await WaitUntilAsync(() => managedDetails ? details.Focused : host.ContainsFocus);
                        if (managedDetails) ProcessKey(details, Keys.Tab | Keys.Shift);
                        else await SendNativeShiftTabAsync(host);
                        await WaitUntilAsync(() => IsNativeClassFocused("SysTreeView32"));
                        await SendNativeShiftTabAsync(host);
                        await WaitUntilAsync(() => band.Focused);

                        // A hidden tree must not leave an invisible browser stop
                        // underneath the managed Details overlay.
                        pane.ExecuteCommand(CommandBar.Cmd.ShowNavPane);
                        await WaitUntilAsync(() => !host.IsNavPaneVisible);
                        pane.PollPath();
                        await WaitUntilAsync(() => details.Visible == managedDetails);
                        Assert.Equal(!managedDetails, host.TabStop);
                        completion.TrySetResult();
                    }
                    catch (Exception ex) { completion.TrySetException(ex); }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { completion.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(45)); }
        finally
        {
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
            folder.Delete(recursive: true);
        }
    }

    private static Task SendNativeShiftTabAsync(ExplorerHost host)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        GetField<BrowserThread>(host, "_browserThread").Post(() =>
        {
            byte[] original = new byte[256];
            NativeMethods.GetKeyboardState(original);
            try
            {
                byte[] modifiers = new byte[256];
                modifiers[(int)Keys.ShiftKey] = 0x80;
                Assert.True(NativeMethods.SetKeyboardState(modifiers));
                var message = Message.Create(NativeMethods.GetFocus(), 0x0100, (IntPtr)Keys.Tab, IntPtr.Zero);
                Assert.True(host.PreFilterMessage(ref message));
                completion.TrySetResult();
            }
            catch (Exception ex) { completion.TrySetException(ex); }
            finally { NativeMethods.SetKeyboardState(original); }
        });
        return completion.Task;
    }

    private static bool IsNativeClassFocused(string expected)
    {
        var name = new System.Text.StringBuilder(256);
        NativeMethods.GetClassName(NativeMethods.GetFocus(), name, name.Capacity);
        return name.ToString() == expected;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(25, timeout.Token);
    }

    // Exercise the same command/dialog-key routing used by the WinForms pump,
    // supplying modifiers explicitly without altering the user's keyboard state.
    private static void ProcessKey(Control control, Keys keys)
    {
        var message = Message.Create(control.Handle, 0x0100, (IntPtr)(keys & Keys.KeyCode), IntPtr.Zero);
        object[] args = [message, keys];
        bool handled = (bool)control.GetType().GetMethod("ProcessCmdKey", PrivateInstance)!
            .Invoke(control, args)!;
        if (!handled)
            control.GetType().GetMethod("ProcessDialogKey", PrivateInstance)!.Invoke(control, [keys]);
    }

    private static T GetField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, PrivateInstance)!.GetValue(instance)!;

    private static Task RunStaAsync(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}

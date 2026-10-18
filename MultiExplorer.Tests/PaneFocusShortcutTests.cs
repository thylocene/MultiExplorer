using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class PaneFocusShortcutTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task AltDigits_FocusRequestedPane_FromManagedAndNativeControls()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.PaneFocus.");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "example.txt"), "example");
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings
                {
                    LeftPanelPath = folder.FullName, RightPanelPath = folder.FullName,
                    LeftPanelTabs = [folder.FullName], RightPanelTabs = [folder.FullName],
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
                    try
                    {
                        PanelView left = GetField<PanelView>(form, "_leftPanel");
                        PanelView right = GetField<PanelView>(form, "_rightPanel");
                        await WaitUntilAsync(() => GetField<bool>(form, "_explorerPanelsLaunched")
                            && !left.IsInitialLoading && !right.IsInitialLoading);
                        left.ExecuteCommand(CommandBar.Cmd.ViewDetails);
                        right.ExecuteCommand(CommandBar.Cmd.ViewDetails);
                        var leftFiles = GetField<ManagedDetailsListView>(left, "_managedDetailsListView");
                        var rightFiles = GetField<ManagedDetailsListView>(right, "_managedDetailsListView");
                        await WaitUntilAsync(() => leftFiles.Visible && rightFiles.Visible
                            && leftFiles.Items.Count == 1 && rightFiles.Items.Count == 1);
                        leftFiles.Items[0].Selected = true;
                        rightFiles.Items[0].Selected = true;

                        var rightBar = GetField<CommandBar>(right, "_commandBar");
                        rightBar.Focus();
                        SendAltDigit(form, rightBar.Handle, Keys.D1);
                        await WaitUntilAsync(() => leftFiles.Focused);
                        Assert.Same(left, GetField<PanelView>(form, "_focusedPanel"));
                        SendAltDigit(form, leftFiles.Handle, Keys.D2);
                        await WaitUntilAsync(() => rightFiles.Focused);
                        Assert.Same(right, GetField<PanelView>(form, "_focusedPanel"));
                        Assert.Single(leftFiles.SelectedIndices);
                        Assert.Single(rightFiles.SelectedIndices);

                        // Native Explorer input has its own STA and forwards the command.
                        right.ExecuteCommand(CommandBar.Cmd.ViewIcons);
                        ExplorerHost host = GetField<List<ExplorerHost>>(right, "_hosts")[0];
                        await WaitUntilAsync(() => !rightFiles.Visible && host.TryGetFileViewBounds(out _));
                        host.FocusFromTab(navigationTree: false);
                        await WaitUntilAsync(() => host.ContainsFocus);
                        var forwarded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        GetField<BrowserThread>(host, "_browserThread").Post(() =>
                        {
                            try
                            {
                                SendAltDigit(host, NativeMethods.GetFocus(), Keys.D1);
                                forwarded.TrySetResult();
                            }
                            catch (Exception ex) { forwarded.TrySetException(ex); }
                        });
                        await forwarded.Task;
                        await WaitUntilAsync(() => leftFiles.Focused);
                        Assert.Same(left, GetField<PanelView>(form, "_focusedPanel"));

                        var address = GetField<PathBar>(left, "_pathBar");
                        address.EditAddress();
                        SendAltDigit(form, GetField<TextBox>(address, "_editor").Handle, Keys.D2);
                        await WaitUntilAsync(() => host.ContainsFocus);

                        var filter = GetField<TextBox>(right, "_filterTextBox");
                        filter.Text = "example";
                        var filteredFiles = GetField<ListView>(right, "_filterListView");
                        await WaitUntilAsync(() => filteredFiles.Visible && filteredFiles.Items.Count == 1);
                        filteredFiles.Items[0].Selected = true;
                        SendAltDigit(form, filter.Handle, Keys.D1);
                        await WaitUntilAsync(() => leftFiles.Focused);
                        Invoke(form, "ToggleCollapseRight");
                        Assert.False(right.Visible);
                        SendAltDigit(form, leftFiles.Handle, Keys.D2);
                        await WaitUntilAsync(() => right.Visible && filteredFiles.Focused);
                        Assert.Equal("example", filter.Text);
                        Assert.Single(filteredFiles.SelectedIndices);
                        Invoke(form, "ToggleCollapseLeft");
                        Assert.False(left.Visible);
                        SendAltDigit(form, filteredFiles.Handle, Keys.D1);
                        await WaitUntilAsync(() => left.Visible && leftFiles.Focused);

                        form.Enabled = false;
                        SendAltDigit(form, leftFiles.Handle, Keys.D2);
                        Assert.Same(left, GetField<PanelView>(form, "_focusedPanel"));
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
        try { await completed.Task.WaitAsync(TimeSpan.FromSeconds(60)); }
        finally
        {
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
            folder.Delete(recursive: true);
        }
    }

    private static void SendAltDigit(IMessageFilter filter, IntPtr window, Keys key)
    {
        byte[] original = new byte[256];
        Assert.True(NativeMethods.GetKeyboardState(original));
        try
        {
            byte[] keyboard = new byte[256];
            keyboard[(int)Keys.Menu] = 0x80;
            Assert.True(NativeMethods.SetKeyboardState(keyboard));
            var message = Message.Create(window, 0x0104, (IntPtr)key, IntPtr.Zero);
            Assert.True(filter.PreFilterMessage(ref message));
        }
        finally { NativeMethods.SetKeyboardState(original); }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition()) await Task.Delay(25, timeout.Token);
    }

    private static T GetField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, PrivateInstance)!.GetValue(instance)!;

    private static void Invoke(object instance, string name) =>
        instance.GetType().GetMethod(name, PrivateInstance)!.Invoke(instance, null);
}

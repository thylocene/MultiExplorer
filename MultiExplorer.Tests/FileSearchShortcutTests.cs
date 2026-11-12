using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class FileSearchShortcutTests
{
    [Fact]
    public async Task CtrlF_OpensSearchFromManagedAndNativeExplorerControls()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.SearchShortcut.");
        DirectoryInfo rightRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "right"));
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings
                {
                    LeftPanelPath = root.FullName, RightPanelPath = rightRoot.FullName,
                    LeftPanelTabs = [root.FullName], RightPanelTabs = [rightRoot.FullName],
                    WindowWidth = 1280, WindowHeight = 720, MinimizeToTray = false,
                    ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    ShowWindowVk = (int)Keys.F23,
                };
                using var form = new MainForm(settings, false, null,
                    synchronizeStartupRegistration: () => Task.CompletedTask,
                    saveSettings: _ => { });
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        PanelView left = Field<PanelView>(form, "_leftPanel")!;
                        PanelView right = Field<PanelView>(form, "_rightPanel")!;
                        await UntilAsync(() => Field<bool>(form, "_explorerPanelsLaunched")
                            && !left.IsInitialLoading && !right.IsInitialLoading);
                        SendCtrlF(form, left.Handle);
                        await UntilAsync(() => Field<FileSearchDialog>(form, "_fileSearchDialog") is not null);
                        FileSearchDialog first = Field<FileSearchDialog>(form, "_fileSearchDialog")!;
                        Assert.Equal(root.FullName, first.Controls.Find("searchLookIn", true).Single().Text);
                        Assert.True(form.Enabled);
                        // MainForm must not steal keyboard shortcuts typed in the
                        // separate search window (including editable histories).
                        SendCtrlF(form, first.Controls.Find("searchFileName", true).Single().Handle, handled: false);
                        first.Close();
                        await UntilAsync(() => Field<FileSearchDialog>(form, "_fileSearchDialog") is null);

                        right.ExecuteCommand(CommandBar.Cmd.ViewIcons);
                        right.ExecuteCommand(CommandBar.Cmd.FocusRightPane);
                        ExplorerHost host = Field<List<ExplorerHost>>(right, "_hosts")![0];
                        await UntilAsync(() => host.TryGetFileViewBounds(out _));
                        var forwarded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        Field<BrowserThread>(host, "_browserThread")!.Post(() =>
                        {
                            try { SendCtrlF(host, host.Handle); forwarded.TrySetResult(); }
                            catch (Exception ex) { forwarded.TrySetException(ex); }
                        });
                        await forwarded.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        await UntilAsync(() => Field<FileSearchDialog>(form, "_fileSearchDialog") is not null);
                        FileSearchDialog second = Field<FileSearchDialog>(form, "_fileSearchDialog")!;
                        Assert.Equal(rightRoot.FullName, second.Controls.Find("searchLookIn", true).Single().Text);
                        second.Close();
                        finished.TrySetResult();
                    }
                    catch (Exception ex) { finished.TrySetException(ex); }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { finished.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await finished.Task.WaitAsync(TimeSpan.FromSeconds(50)); }
        finally
        {
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
            root.Delete(true);
        }
    }

    private static void SendCtrlF(IMessageFilter filter, IntPtr window, bool handled = true)
    {
        byte[] original = new byte[256];
        Assert.True(NativeMethods.GetKeyboardState(original));
        try
        {
            byte[] keyboard = new byte[256];
            keyboard[(int)Keys.ControlKey] = 0x80;
            Assert.True(NativeMethods.SetKeyboardState(keyboard));
            Message message = Message.Create(window, 0x100, (IntPtr)Keys.F, IntPtr.Zero);
            Assert.Equal(handled, filter.PreFilterMessage(ref message));
        }
        finally { NativeMethods.SetKeyboardState(original); }
    }
    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition()) await Task.Delay(25, timeout.Token);
    }
    private static T? Field<T>(object instance, string name) =>
        (T?)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance);
}

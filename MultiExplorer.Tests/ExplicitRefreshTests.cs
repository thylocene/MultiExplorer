using System.Reflection;
using System.Text;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ExplicitRefreshTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task F5_RefreshesTheFocusedPaneThroughManagedAndNativeKeyboardPaths(bool native)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.Refresh.Tests.").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "keep.txt"), "Selected file");
            var settings = new AppSettings
            {
                LeftPanelPath = root, RightPanelPath = root, LeftPanelTabs = [root], RightPanelTabs = [root],
                WindowWidth = 1280, WindowHeight = 720, MinimizeToTray = false,
                ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, ShowWindowVk = (int)Keys.F23,
            };
            await OnMainWindowAsync(settings, async form =>
            {
                PanelView[] panels = [Field<PanelView>(form, "_leftPanel"), Field<PanelView>(form, "_rightPanel")];
                await UntilAsync(() => Field<bool>(form, "_explorerPanelsLaunched") && panels.All(panel => !panel.IsInitialLoading));
                foreach (PanelView panel in panels)
                {
                    panel.ExecuteCommand(CommandBar.Cmd.ViewDetails);
                    var list = Field<ManagedDetailsListView>(panel, "_managedDetailsListView");
                    await UntilAsync(() => list.Visible && list.Items.Count == 1);
                    list.Items[0].Selected = true;
                    ExplorerHost host = panel.ActiveHost!;
                    if (native)
                    {
                        panel.ExecuteCommand(CommandBar.Cmd.ViewIcons);
                        await UntilAsync(() => !list.Visible && host.TryGetFileViewBounds(out _));
                        int before = host.ShellRefreshCount;
                        await SendNativeF5Async(host);
                        await UntilAsync(() => host.ShellRefreshCount > before);
                    }
                    else
                    {
                        int loads = 0;
                        list.DirectoryLoadCompleted += (_, _) => loads++;
                        list.Focus();
                        Assert.Same(panel, Field<PanelView>(form, "_focusedPanel"));
                        byte[] previous = new byte[256];
                        Assert.True(NativeMethods.GetKeyboardState(previous));
                        try
                        {
                            NativeMethods.SetKeyboardState(new byte[256]);
                            var message = Message.Create(list.Handle, 0x100, (IntPtr)Keys.F5, IntPtr.Zero);
                            Assert.True(form.PreFilterMessage(ref message));
                        }
                        finally { NativeMethods.SetKeyboardState(previous); }
                        await UntilAsync(() => loads > 0);
                        Assert.Equal(Path.Combine(root, "keep.txt"), list.SelectedPath);
                    }
                    Assert.True(ExplorerHost.PathsReferToSameFolder(root, host.GetCurrentPath()));
                }
            });
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task F5_RefreshesNetworkOnItsBrowserThreadWithoutChangingTheLocation()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var panel = new PanelView { Dock = DockStyle.Fill };
            form.Controls.Add(panel);
            panel.BeginInitialLoading(ShellWebNavigation.NetworkFolder);
            panel.Launch([ShellWebNavigation.NetworkFolder]);
            await UntilAsync(() => !panel.IsInitialLoading && panel.ActiveHost!.TryGetFileViewBounds(out _));
            ExplorerHost host = panel.ActiveHost!;
            int before = host.ShellRefreshCount;
            await SendNativeF5Async(host);
            await UntilAsync(() => host.ShellRefreshCount > before);
            Assert.Equal(ShellWebNavigation.NetworkFolder, host.GetCurrentPath());
        });
    }

    private static Task SendNativeF5Async(ExplorerHost host) => Field<BrowserThread>(host, "_browserThread").InvokeAsync(() =>
    {
        IntPtr input = IntPtr.Zero;
        NativeMethods.EnumChildWindows(host.Handle, (window, _) =>
        {
            var name = new StringBuilder(64);
            NativeMethods.GetClassName(window, name, name.Capacity);
            if (name.ToString() is not ("DirectUIHWND" or "SysListView32")) return true;
            input = window;
            return false;
        }, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, input);
        byte[] previous = new byte[256];
        Assert.True(NativeMethods.GetKeyboardState(previous));
        try
        {
            Assert.True(NativeMethods.SetKeyboardState(new byte[256]));
            var message = Message.Create(input, 0x100, (IntPtr)Keys.F5, IntPtr.Zero);
            Assert.True(host.PreFilterMessage(ref message));
        }
        finally { NativeMethods.SetKeyboardState(previous); }
    });

    private static T Field<T>(object instance, string name) => (T)instance.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static async Task OnMainWindowAsync(AppSettings settings, Func<MainForm, Task> action)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainForm(settings, startInSystemTray: false, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask, saveSettings: static _ => { });
                form.Location = new(-30000, -30000);
                form.Shown += async (_, _) =>
                {
                    try { await action(form); complete.TrySetResult(); }
                    catch (Exception ex) { complete.TrySetException(ex); }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { complete.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await complete.Task.WaitAsync(TimeSpan.FromSeconds(60)); }
        finally { await exited.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        while (!condition()) await Task.Delay(30, timeout.Token);
    }
}

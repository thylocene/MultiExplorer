using System.Reflection;
using System.Text;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ExplorerResumeThemeTests(ITestOutputHelper output)
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TrayRestore_PaintsBeforeRevealAndRepairsColorsWithoutRecreatingViews(
        bool lateReset, bool direct3D)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.ResumeTheme.");
        string selectedFile = Path.Combine(folder.FullName, "selected.txt");
        await File.WriteAllTextAsync(selectedFile, "preserve this selection");
        for (int index = 0; index < 80; index++)
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, $"item-{index:00}.txt"), "scrollbar");
        string? previousOperations = Environment.GetEnvironmentVariable(
            FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable,
            Path.Combine(folder.FullName, "operations"));
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async _ =>
            {
                ApplicationTheme previousTheme = ThemeManager.Current;
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                var settings = new AppSettings
                {
                    ApplicationTheme = nameof(ApplicationTheme.Dark),
                    LeftPanelTabs = [folder.FullName], RightPanelTabs = [folder.FullName],
                    LeftPanelPath = folder.FullName, RightPanelPath = folder.FullName,
                    WindowWidth = 1280, WindowHeight = 720, MinimizeToTray = false,
                    UseDirect3DRendering = direct3D,
                    ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    ShowWindowVk = (int)Keys.F23,
                };
                using var main = new MainForm(settings, false, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask,
                    saveSettings: static _ => { });
                try
                {
                    main.Location = new(-32000, -32000);
                    main.Show();
                    var left = Field<PanelView>(main, "_leftPanel");
                    var right = Field<PanelView>(main, "_rightPanel");
                    await UntilAsync(() => left.ActiveHost is not null && right.ActiveHost is not null
                        && !left.IsInitialLoading && !right.IsInitialLoading);
                    ExplorerHost[] hosts = [left.ActiveHost!, right.ActiveHost!];
                    ManagedDetailsListView[] lists = [Field<ManagedDetailsListView>(left, "_managedDetailsListView"),
                        Field<ManagedDetailsListView>(right, "_managedDetailsListView")];
                    await UntilAsync(() => lists.All(list => list.HasLoadedDirectory(folder.FullName)));
                    if (direct3D) await UntilAsync(() => lists.All(list => list.Direct3DRenderingActive));
                    foreach (ManagedDetailsListView list in lists)
                    {
                        ListViewItem selected = list.Items.Cast<ListViewItem>()
                            .Single(item => string.Equals(item.Tag as string, selectedFile, StringComparison.OrdinalIgnoreCase));
                        selected.Selected = true;
                        selected.Focused = true;
                        selected.EnsureVisible();
                    }
                    int[] topRows = lists.Select(list => list.TopItem!.Index).ToArray();
                    IntPtr[] listHandles = lists.Select(list => list.Handle).ToArray();
                    IntPtr mainHandle = main.Handle;
                    BrowserThread[] threads = hosts.Select(host => Field<BrowserThread>(host, "_browserThread")).ToArray();
                    object[] browsers = hosts.Select(host => Field<object>(host, "_browser")).ToArray();
                    IntPtr[] trees = new IntPtr[2];
                    for (int index = 0; index < threads.Length; index++)
                    {
                        int pane = index;
                        await threads[pane].InvokeAsync(() => trees[pane] = FindTree(threads[pane].Handle));
                        Assert.NotEqual(IntPtr.Zero, trees[pane]);
                        hosts[pane].SelectItemPath(selectedFile);
                    }
                    await UntilAsync(() => hosts.All(host => host.GetSelectedFileSystemPathsSnapshot()
                        .Contains(selectedFile, StringComparer.OrdinalIgnoreCase)));

                    var restoreTiming = Stopwatch.StartNew();
                    typeof(MainForm).GetMethod("HideMainWindowToTray", PrivateInstance)!.Invoke(main, null);
                    Assert.False(main.Visible);
                    using var presentation = new RestorePaintObserver(main.Handle, main.Handle);
                    var managedPaint = new List<RestorePaintObserver>();
                    var nativePaint = new RestorePaintObserver?[2];
                    foreach (PanelView pane in new[] { left, right })
                    {
                        foreach (string field in new[] { "_tabBar", "_pathBar", "_explorerCommandBand",
                            "_itemCountBar", "_managedDetailsListView" })
                            managedPaint.Add(new RestorePaintObserver(Field<Control>(pane, field).Handle, main.Handle));
                    }
                    managedPaint.Add(new RestorePaintObserver(Field<Control>(main, "_statusBar").Handle, main.Handle));
                    for (int index = 0; index < threads.Length; index++)
                    {
                        int pane = index;
                        IntPtr mainWindow = main.Handle;
                        await threads[pane].InvokeAsync(() => nativePaint[pane] = new RestorePaintObserver(
                            trees[pane], mainWindow));
                    }
                    try
                    {
                        if (!lateReset) await ResetColorsAsync();
                        typeof(MainForm).GetMethod("ShowMainWindow", PrivateInstance)!.Invoke(main, null);
                        output.WriteLine($"Hide/show returned after {restoreTiming.ElapsedMilliseconds} ms.");
                        Assert.True(main.Visible);
                        Assert.True(presentation.ShownWhileCloaked,
                            "The restored window was exposed before its child controls repainted.");
                        await UntilAsync(() => Field<CancellationTokenSource?>(main, "_trayRestoreCancellation") is null);
                        Assert.False(IsCloaked(main.Handle));
                        Assert.All(managedPaint, observer => Assert.True(observer.PaintedWhileCloaked,
                            $"Managed window {observer.Handle} did not paint before reveal."));
                        Assert.All(nativePaint, observer => Assert.True(observer!.PaintedWhileCloaked,
                            "The native navigation view did not paint before reveal."));
                        // Both managed file lists have a vertical scrollbar. Its
                        // non-client frame must be repainted before DWM reveals it.
                        foreach (RestorePaintObserver list in managedPaint.Where((_, index) => index is 4 or 9))
                            Assert.True(list.FramePaintedWhileCloaked, "A file-list scrollbar was exposed before repaint.");
                        if (lateReset)
                        {
                            // Let the first restore pass finish, then model Windows
                            // resetting the native palette later in resume processing.
                            foreach (BrowserThread thread in threads) await thread.InvokeAsync(static () => { });
                            output.WriteLine($"Native queues drained after {restoreTiming.ElapsedMilliseconds} ms.");
                            await Task.Delay(100);
                            await ResetColorsAsync();
                            output.WriteLine($"Late palette reset after {restoreTiming.ElapsedMilliseconds} ms.");
                        }

                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        while (true)
                        {
                            bool correct = true;
                            for (int index = 0; index < threads.Length; index++)
                            {
                                int pane = index;
                                await threads[pane].InvokeAsync(() => correct &=
                                    NativeMethods.SendMessageI(trees[pane], 0x111F, IntPtr.Zero, IntPtr.Zero)
                                        == (IntPtr)ColorRef(ThemeManager.NavigationPane)
                                    && NativeMethods.SendMessageI(trees[pane], 0x1120, IntPtr.Zero, IntPtr.Zero)
                                        == (IntPtr)ColorRef(ThemeManager.Text));
                            }
                            if (correct) break;
                            await Task.Delay(20, timeout.Token);
                        }
                        for (int index = 0; index < hosts.Length; index++)
                        {
                            Assert.Same(browsers[index], Field<object>(hosts[index], "_browser"));
                            Assert.Equal(folder.FullName, hosts[index].GetCurrentPath());
                            Assert.Contains(selectedFile, hosts[index].GetSelectedFileSystemPathsSnapshot());
                            Assert.Equal(listHandles[index], lists[index].Handle);
                            Assert.Equal(topRows[index], lists[index].TopItem!.Index);
                            Assert.Contains(selectedFile, lists[index].SelectedPaths);
                        }
                        Assert.Equal(mainHandle, main.Handle);

                        // A cancelled restore must not reveal a window hidden again
                        // by the hotkey or leave the next restore permanently cloaked.
                        for (int attempt = 0; attempt < 2; attempt++)
                        {
                            InvokeMain("HideMainWindowToTray");
                            InvokeMain("ShowMainWindow");
                            InvokeMain("HideMainWindowToTray");
                            await Task.Delay(50);
                            Assert.False(main.Visible);
                            Assert.False(IsCloaked(main.Handle));
                            InvokeMain("ShowMainWindow");
                            await UntilAsync(() => Field<CancellationTokenSource?>(main, "_trayRestoreCancellation") is null);
                            Assert.True(main.Visible);
                            Assert.False(IsCloaked(main.Handle));
                        }

                        void InvokeMain(string name) =>
                            typeof(MainForm).GetMethod(name, PrivateInstance)!.Invoke(main, null);
                    }
                    finally
                    {
                        foreach (RestorePaintObserver observer in managedPaint) observer.Dispose();
                        for (int index = 0; index < threads.Length; index++)
                        {
                            int pane = index;
                            await threads[pane].InvokeAsync(() => nativePaint[pane]?.Dispose());
                        }
                    }

                    async Task ResetColorsAsync()
                    {
                        for (int index = 0; index < threads.Length; index++)
                        {
                            int pane = index;
                            await threads[pane].InvokeAsync(() =>
                            {
                                // Preserve the application's already-themed marker.
                                Assert.False(ThemeManager.MarkNativeThemeIfChanged(trees[pane], dark: true));
                                NativeMethods.SendMessageI(trees[pane], 0x111D, IntPtr.Zero, (IntPtr)ColorRef(Color.White));
                                NativeMethods.SendMessageI(trees[pane], 0x111E, IntPtr.Zero, (IntPtr)ColorRef(Color.Black));
                            });
                        }
                    }
                }
                finally
                {
                    main.Close();
                    ThemeManager.SetCurrent(previousTheme);
                }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousOperations);
            DirectorySnapshotCache.Invalidate(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    private static int ColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    private static bool IsCloaked(IntPtr window)
    {
        Assert.Equal(0, DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int))); // DWMWA_CLOAKED
        return cloaked != 0;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute,
        out int value, int size);

    private sealed class RestorePaintObserver : NativeWindow, IDisposable
    {
        private readonly IntPtr _mainWindow;
        internal bool ShownWhileCloaked { get; private set; }
        internal bool PaintedWhileCloaked { get; private set; }
        internal bool FramePaintedWhileCloaked { get; private set; }

        internal RestorePaintObserver(IntPtr window, IntPtr mainWindow)
        {
            _mainWindow = mainWindow;
            AssignHandle(window);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0018 && message.WParam != IntPtr.Zero) // WM_SHOWWINDOW
                ShownWhileCloaked |= IsCloaked(_mainWindow);
            if (message.Msg == 0x000F) // WM_PAINT
                PaintedWhileCloaked |= IsCloaked(_mainWindow);
            if (message.Msg == 0x0085) // WM_NCPAINT
                FramePaintedWhileCloaked |= IsCloaked(_mainWindow);
            base.WndProc(ref message);
        }

        public void Dispose() => ReleaseHandle();
    }

    private static IntPtr FindTree(IntPtr root)
    {
        IntPtr tree = IntPtr.Zero;
        NativeMethods.EnumChildWindows(root, (child, _) =>
        {
            var name = new StringBuilder(64);
            NativeMethods.GetClassName(child, name, name.Capacity);
            if (name.ToString() != "SysTreeView32") return true;
            tree = child;
            return false;
        }, IntPtr.Zero);
        return tree;
    }

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, PrivateInstance)!.GetValue(instance)!;

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
}

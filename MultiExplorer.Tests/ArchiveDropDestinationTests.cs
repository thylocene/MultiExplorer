using System.Reflection;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ArchiveDropDestinationTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData("background")]
    [InlineData("folder")]
    [InlineData("filtered-folder")]
    [InlineData("breadcrumb")]
    [InlineData("navigation")]
    public async Task OppositePaneDrop_ExtractsTheSelectedFilesIntoTheTargetFolder(string target)
    {
        if (target == "navigation")
        {
            await NavigationTargetRoutesTheSelectionAsync();
            return;
        }
        await ArchiveDragDropTests.WithArchiveAsync(async (root, archive) =>
        {
            string output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            string child = Directory.CreateDirectory(Path.Combine(output, "target")).FullName;
            string current = target == "breadcrumb" ? child : output;
            string expected = target is "folder" or "filtered-folder" ? child : output;
            string? previousQueue = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
            try
            {
                await PanelInitialLoadingTests.RunOnStaAsync(async form =>
                {
                    var settings = new AppSettings
                    {
                        BrowseArchivesAsFolders = true, UseDirect3DRendering = false,
                        LeftPanelTabs = [root], LeftPanelPath = root,
                        RightPanelTabs = [current], RightPanelPath = current,
                        WindowWidth = 1400, WindowHeight = 800, MinimizeToTray = false,
                        ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                        ShowWindowVk = (int)Keys.F23,
                    };
                    using var main = new MainForm(settings, false, null,
                        synchronizeStartupRegistration: static () => Task.CompletedTask, saveSettings: static _ => { });
                    try
                    {
                        main.Location = new(-30000, -30000);
                        main.Show(form);
                        var left = Field<PanelView>(main, "_leftPanel");
                        var right = Field<PanelView>(main, "_rightPanel");
                        await UntilAsync(() => left.ActiveHost is not null && right.ActiveHost is not null
                            && !left.IsInitialLoading && !right.IsInitialLoading);
                        var details = Field<ManagedDetailsListView>(right, "_managedDetailsListView");
                        right.ExecuteCommand(CommandBar.Cmd.ViewDetails);
                        await UntilAsync(() => details.Visible && details.HasCompletedLoad(current));
                        typeof(ManagedDetailsListView).GetField("_suppressFolderRefreshUntilUtc", Hidden)!
                            .SetValue(details, DateTime.MaxValue);
                        Assert.True((bool)Invoke(left, "TryOpenArchive", archive)!);
                        await UntilAsync(() => typeof(PanelView).GetProperty("ActiveArchive", Hidden)!.GetValue(left)
                            is ArchiveBrowserControl { IsBusy: false });
                        var source = (ArchiveBrowserControl)typeof(PanelView).GetProperty("ActiveArchive", Hidden)!.GetValue(left)!;
                        ArchiveDragDropTests.Select(source, "one.txt", "two.txt");
                        DataObject data = ArchiveDragData.Create(source.CaptureDragSelection()!);
                        if (target == "navigation")
                        {
                            ExplorerHost host = right.ActiveHost!;
                            await host.RestoreNavigationPaneForStartupAsync(output, CancellationToken.None);
                            var thread = Field<BrowserThread>(host, "_browserThread");
                            string? selectedPath = null;
                            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                            {
                                while (!string.Equals(selectedPath, output, StringComparison.OrdinalIgnoreCase))
                                {
                                    await thread.InvokeAsync(() => selectedPath = (string?)Invoke(host, "GetSelectedNavigationPath"), timeout.Token);
                                    if (!string.Equals(selectedPath, output, StringComparison.OrdinalIgnoreCase))
                                        await Task.Delay(100, timeout.Token);
                                }
                            }
                            await thread.InvokeAsync(() =>
                            {
                                var drop = Field<ShellFileDropTarget>(host, "_navigationDropTarget");
                                IntPtr tree = (IntPtr)typeof(ExplorerHost).GetField("_navigationDropTargetWindow", Hidden)!.GetValue(host)!;
                                Assert.NotEqual(IntPtr.Zero, tree);
                                IntPtr selected = NativeMethods.SendMessageI(tree, NativeMethods.TVM_GETNEXTITEM,
                                    (IntPtr)NativeMethods.TVGN_CARET, IntPtr.Zero);
                                Assert.NotEqual(IntPtr.Zero, selected);
                                NativeMethods.SendMessageI(tree, 0x1114 /* TVM_ENSUREVISIBLE */, IntPtr.Zero, selected);
                                IntPtr buffer = Marshal.AllocHGlobal(Marshal.SizeOf<NativeMethods.RECT>());
                                try
                                {
                                    Marshal.WriteIntPtr(buffer, selected);
                                    Assert.NotEqual(IntPtr.Zero, NativeMethods.SendMessageI(tree, 0x1104, (IntPtr)1, buffer));
                                    NativeMethods.RECT rect = Marshal.PtrToStructure<NativeMethods.RECT>(buffer);
                                    Assert.True(NativeMethods.GetClientRect(tree, out NativeMethods.RECT client));
                                    var point = new NativeMethods.POINT(Math.Clamp(rect.Left + 4, 2, client.Right - 2),
                                        (rect.Top + rect.Bottom) / 2);
                                    Assert.True(NativeMethods.ClientToScreen(tree, ref point));
                                    var screen = new NativeMethods.POINTL { x = point.x, y = point.y };
                                    string? resolved = (string?)Invoke(host, "GetArchiveNavigationDropDestination", screen);
                                    uint effect = NativeMethods.DROPEFFECT_COPY;
                                    drop.DragEnter(data, 0, screen, ref effect);
                                    Assert.True(effect == NativeMethods.DROPEFFECT_COPY,
                                        $"Navigation target={resolved}; expected={output}; label={rect.Left},{rect.Top},{rect.Right},{rect.Bottom}; tree={client.Right}x{client.Bottom}.");
                                    drop.Drop(data, 0, screen, ref effect);
                                    Assert.Equal(NativeMethods.DROPEFFECT_COPY, effect);
                                }
                                finally { Marshal.FreeHGlobal(buffer); }
                            });
                        }
                        else
                        {
                            Control owner = details;
                            object handler = details;
                            string enter = "OnDragEnter", drop = "OnDragDrop";
                            Point point;
                            if (target == "breadcrumb")
                            {
                                var bar = Field<PathBar>(right, "_pathBar");
                                bar.Refresh();
                                point = Enumerable.Range(0, bar.Width).Select(x => new Point(x, bar.Height / 2))
                                    .First(location => string.Equals(bar.GetArchiveDropDestination(location), output,
                                        StringComparison.OrdinalIgnoreCase));
                                owner = bar; handler = bar;
                                enter = "OnArchiveDragOver"; drop = "OnArchiveDragDrop";
                            }
                            else if (target == "filtered-folder")
                            {
                                Field<TextBox>(right, "_filterTextBox").Text = "target";
                                var filtered = Field<ListView>(right, "_filterListView");
                                await UntilAsync(() => filtered.Visible && filtered.VirtualListSize == 1);
                                point = filtered.Items[0].Bounds.Location + new Size(12, 8);
                                owner = filtered; handler = right;
                                enter = "OnFilterDragEnter"; drop = "OnFilterDragDrop";
                            }
                            else if (target == "folder")
                                point = details.Items[0].Bounds.Location + new Size(12, 8);
                            else point = new Point(20, details.ClientSize.Height - 20);
                            Point screen = owner.PointToScreen(point);
                            var args = new DragEventArgs(data, 0, screen.X, screen.Y, DragDropEffects.Copy, DragDropEffects.None);
                            Invoke(handler, enter, owner, args);
                            Assert.Equal(DragDropEffects.Copy, args.Effect);
                            Invoke(handler, drop, owner, args);
                            Assert.Equal(DragDropEffects.Copy, args.Effect);
                        }
                        await UntilAsync(() => !source.IsBusy && File.Exists(Path.Combine(expected, "one.txt"))
                            && File.Exists(Path.Combine(expected, "two.txt")));
                        Assert.Equal("first", await File.ReadAllTextAsync(Path.Combine(expected, "one.txt")));
                        Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(expected, "two.txt")));
                        Assert.False(Directory.Exists(Path.Combine(expected, "nested")));
                        Assert.True(left.IsBrowsingArchive);
                        Assert.Equal(2, source.SelectionCount);
                        Assert.True(ExplorerHost.PathsReferToSameFolder(current, right.ActiveHost!.GetCurrentPath()));
                        if (target == "background")
                        {
                            await UntilAsync(() => Enumerable.Range(0, details.Items.Count)
                                .Select(index => details.Items[index].Tag as string)
                                .Contains(Path.Combine(expected, "two.txt")));
                            Assert.Contains(Enumerable.Range(0, details.Items.Count),
                                index => details.Items[index].Tag as string == Path.Combine(expected, "one.txt"));
                        }
                    }
                    finally
                    {
                        typeof(MainForm).GetField("_forceClose", Hidden)!.SetValue(main, true);
                        main.Close();
                        Field<OperationManager>(main, "_operations").Dispose();
                        foreach (string name in new[] { "_pathPollTimer", "_statusClearTimer", "_trayIcon", "_trayMenu" })
                            Field<IDisposable>(main, name).Dispose();
                        AppLog.MessageLogged -= (Action<LogEntry>)Delegate.CreateDelegate(typeof(Action<LogEntry>),
                            main, typeof(MainForm).GetMethod("OnLogMessage", Hidden)!);
                        Application.RemoveMessageFilter(main);
                    }
                });
            }
            finally { Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousQueue); }
        });
    }

    private static async Task NavigationTargetRoutesTheSelectionAsync()
    {
        await ArchiveDragDropTests.WithArchiveAsync(async (_, archive) =>
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                string drive = Path.GetPathRoot(Environment.SystemDirectory)!;
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([drive]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                using var source = new ArchiveBrowserControl(archive) { Visible = false };
                form.Controls.Add(source);
                source.Visible = true;
                await source.LoadArchiveAsync();
                ArchiveDragDropTests.Select(source, "one.txt", "two.txt");
                ArchiveDragSelection selection = source.CaptureDragSelection()!;
                source.Visible = false;
                ArchiveDropEventArgs? captured = null;
                panel.ArchiveDropRequested += (_, request) => captured = request;
                ExplorerHost host = panel.ActiveHost!;
                var thread = Field<BrowserThread>(host, "_browserThread");
                await host.RestoreNavigationPaneForStartupAsync(drive, CancellationToken.None);
                await thread.InvokeAsync(() =>
                {
                    IntPtr tree = Field<IntPtr>(host, "_navigationDropTargetWindow");
                    var nodes = new Stack<IntPtr>();
                    nodes.Push(NativeMethods.SendMessageI(tree, NativeMethods.TVM_GETNEXTITEM, IntPtr.Zero, IntPtr.Zero));
                    MethodInfo getName = typeof(ExplorerHost).GetMethod("TreeItemText", BindingFlags.Static | BindingFlags.NonPublic)!;
                    while (nodes.TryPop(out IntPtr node))
                    {
                        if (node == IntPtr.Zero) continue;
                        if ((string)getName.Invoke(null, [tree, node])! == "This PC")
                            NativeMethods.SendMessageI(tree, 0x1102 /* TVM_EXPAND */, (IntPtr)2, node);
                        nodes.Push(NativeMethods.SendMessageI(tree, NativeMethods.TVM_GETNEXTITEM, (IntPtr)NativeMethods.TVGN_NEXT, node));
                        nodes.Push(NativeMethods.SendMessageI(tree, NativeMethods.TVM_GETNEXTITEM, (IntPtr)NativeMethods.TVGN_CHILD, node));
                    }
                });
                await Task.Delay(500);
                await thread.InvokeAsync(() =>
                {
                    var target = Field<ShellFileDropTarget>(host, "_navigationDropTarget");
                    IntPtr tree = Field<IntPtr>(host, "_navigationDropTargetWindow");
                    IntPtr selected = NativeMethods.SendMessageI(tree, NativeMethods.TVM_GETNEXTITEM,
                        (IntPtr)NativeMethods.TVGN_CARET, IntPtr.Zero);
                    var names = new List<string>();
                    var pending = new Stack<IntPtr>();
                    pending.Push(NativeMethods.SendMessageI(tree, NativeMethods.TVM_GETNEXTITEM, IntPtr.Zero, IntPtr.Zero));
                    MethodInfo nameMethod = typeof(ExplorerHost).GetMethod("TreeItemText", BindingFlags.Static | BindingFlags.NonPublic)!;
                    MethodInfo pathMethod = typeof(ExplorerHost).GetMethod("GetNavigationPathFromTreeItem", BindingFlags.Static | BindingFlags.NonPublic)!;
                    while (pending.TryPop(out IntPtr node) && names.Count < 300)
                    {
                        if (node == IntPtr.Zero) continue;
                        string name = (string)nameMethod.Invoke(null, [tree, node])!;
                        names.Add(name);
                        string? path = (string?)pathMethod.Invoke(null, [tree, node]);
                        if (string.Equals(path, drive, StringComparison.OrdinalIgnoreCase)) { selected = node; break; }
                        pending.Push(NativeMethods.SendMessageI(tree, NativeMethods.TVM_GETNEXTITEM, (IntPtr)NativeMethods.TVGN_NEXT, node));
                        pending.Push(NativeMethods.SendMessageI(tree, NativeMethods.TVM_GETNEXTITEM, (IntPtr)NativeMethods.TVGN_CHILD, node));
                    }
                    NativeMethods.SendMessageI(tree, 0x1114, IntPtr.Zero, selected);
                    IntPtr buffer = Marshal.AllocHGlobal(Marshal.SizeOf<NativeMethods.RECT>());
                    try
                    {
                        Marshal.WriteIntPtr(buffer, selected);
                        Assert.NotEqual(IntPtr.Zero, NativeMethods.SendMessageI(tree, 0x1104, (IntPtr)1, buffer));
                        NativeMethods.RECT rect = Marshal.PtrToStructure<NativeMethods.RECT>(buffer);
                        var point = new NativeMethods.POINT(rect.Left + 4, (rect.Top + rect.Bottom) / 2);
                        NativeMethods.ClientToScreen(tree, ref point);
                        var screen = new NativeMethods.POINTL { x = point.x, y = point.y };
                        string destination = (string)Invoke(host, "GetArchiveNavigationDropDestination", screen)!;
                        Assert.True(string.Equals(drive, destination, StringComparison.OrdinalIgnoreCase),
                            $"Expected navigation drive {drive}; resolved {destination}; selected={(string)nameMethod.Invoke(null, [tree, selected])!}; nodes={string.Join(" | ", names)}; point={point.x},{point.y}.");
                        DataObject data = ArchiveDragData.Create(selection);
                        uint effect = NativeMethods.DROPEFFECT_COPY;
                        target.DragEnter(data, 0, screen, ref effect);
                        Assert.Equal(NativeMethods.DROPEFFECT_COPY, effect);
                        target.Drop(data, 0, screen, ref effect);
                        Assert.Equal(NativeMethods.DROPEFFECT_COPY, effect);
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                });
                await UntilAsync(() => captured is not null);
                Assert.Equal(drive, captured!.Destination, ignoreCase: true);
                Assert.Equal(selection.SourceId, captured.Selection.SourceId);
                Assert.Equal(selection.Entries, captured.Selection.Entries);
                // Observe routing only: never write test files into a drive root.
            }));
    }

    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Hidden)!.GetValue(owner)!;
    private static object? Invoke(object owner, string name, params object?[] args) =>
        owner.GetType().GetMethod(name, Hidden | BindingFlags.DeclaredOnly)!.Invoke(owner, args);
    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
}

using System.Collections.Specialized;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class FilterInputTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NavigationCommands_UseFolderInsteadOfFileListSelection(
        bool nativeView, bool keyboard)
    {
        string projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        DirectoryInfo folder = Directory.CreateDirectory(Path.Combine(projectRoot, "tmp",
            $"navigation-commands-{Guid.NewGuid():N}"));
        string file = Path.Combine(folder.FullName, "selected.txt");
        await File.WriteAllTextAsync(file, "keep this file");
        string operations = Path.Combine(folder.FullName, "operations");
        string? previousOperations = Environment.GetEnvironmentVariable(
            FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, operations);
        try
        {
            await RunOnStaFormAsync(async form =>
            {
                IDataObject? previousClipboard = Clipboard.GetDataObject();
                try
                {
                    Clipboard.SetText("No files on the clipboard");
                    IReadOnlyList<string>? deleteTargets = null;
                    using var manager = new OperationManager(() => null, (_, paths) =>
                    {
                        deleteTargets = paths;
                        return false;
                    });
                    using var panel = new PanelView { Dock = DockStyle.Fill };
                    form.Controls.Add(panel);
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                    panel.Launch([folder.FullName]);
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                    ExplorerHost host = panel.ActiveHost!;
                    BrowserThread thread = GetField<BrowserThread>(host, "_browserThread");
                    var list = GetField<ManagedDetailsListView>(panel, "_managedDetailsListView");
                    var bar = GetField<CommandBar>(panel, "_commandBar");
                    var band = GetField<ExplorerCommandBand>(panel, "_explorerCommandBand");
                    var commands = GetField<Dictionary<ToolStripItem, CommandBar.Cmd>>(band, "_commands");
                    ToolStripItem Menu(CommandBar.Cmd command) => commands.Single(pair => pair.Value == command).Key;
                    void AssertEnabled(CommandBar.Cmd command, bool expected)
                    {
                        Assert.Equal(expected, Menu(command).Enabled);
                        foreach (var (item, value) in GetField<Dictionary<ToolStripItem, CommandBar.Cmd>>(bar, "_commands"))
                            if (value == command) Assert.Equal(expected, item.Enabled);
                    }

                    panel.ExecuteCommand(nativeView ? CommandBar.Cmd.ViewIcons : CommandBar.Cmd.ViewDetails);
                    await host.RestoreNavigationPaneForStartupAsync(folder.FullName);
                    if (nativeView)
                    {
                        await WaitUntilAsync(() => !list.Visible);
                        host.SelectNone();
                        await WaitUntilAsync(() => host.GetCommandSelectionSnapshot().Count == 0);
                    }
                    else
                    {
                        await WaitUntilAsync(() => list.Visible && list.Items.Count > 0);
                        list.SelectedIndices.Clear();
                    }
                    panel.PollPath();
                    AssertEnabled(CommandBar.Cmd.Copy, false);

                    string? selectedNavigationPath = null;
                    for (int attempt = 0; attempt < 40; attempt++)
                    {
                        await thread.InvokeAsync(() => selectedNavigationPath =
                            (string?)typeof(ExplorerHost).GetMethod("GetSelectedNavigationPath",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                                .Invoke(host, null));
                        if (ExplorerHost.PathsReferToSameFolder(selectedNavigationPath, folder.FullName)) break;
                        await Task.Delay(100);
                    }
                    Assert.True(ExplorerHost.PathsReferToSameFolder(selectedNavigationPath, folder.FullName),
                        $"Expected tree folder '{folder.FullName}', selected '{selectedNavigationPath}'.");

                    IntPtr tree = (IntPtr)typeof(ExplorerHost).GetMethod("FindDescendant",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(null, [host.Handle, "SysTreeView32"])!;
                    Assert.NotEqual(IntPtr.Zero, tree);
                    if (keyboard) host.FocusFromTab(navigationTree: true);
                    else await thread.InvokeAsync(() =>
                    {
                        // Restore selected the real Shell tree item. Dispatch its
                        // mouse-up input through the same message hook as a click.
                        var input = Message.Create(tree, 0x0202, IntPtr.Zero, IntPtr.Zero);
                        host.PreFilterMessage(ref input);
                    });
                    try
                    {
                        await WaitUntilAsync(() => host.GetNavigationCommandSelectionSnapshot()?.Paths
                            .Contains(folder.FullName, StringComparer.OrdinalIgnoreCase) == true);
                    }
                    catch (OperationCanceledException)
                    {
                        ShellSelectionSnapshot? snapshot = host.GetNavigationCommandSelectionSnapshot();
                        throw new InvalidOperationException($"Tree command snapshot: {snapshot}; "
                            + $"paths: {string.Join(", ", snapshot?.Paths ?? [])}; host: {host.GetCurrentPath()}");
                    }
                    await WaitUntilAsync(() => Menu(CommandBar.Cmd.Copy).Enabled);
                    foreach (CommandBar.Cmd command in new[] { CommandBar.Cmd.Cut, CommandBar.Cmd.Copy,
                        CommandBar.Cmd.CopyPaths, CommandBar.Cmd.Rename, CommandBar.Cmd.Delete, CommandBar.Cmd.Properties })
                        AssertEnabled(command, true);
                    AssertEnabled(CommandBar.Cmd.Paste, false);
                    await WaitUntilAsync(() => Menu(CommandBar.Cmd.SelectAll).Enabled);
                    AssertEnabled(CommandBar.Cmd.SelectAll, true);
                    AssertEnabled(CommandBar.Cmd.SelectNone, false);
                    AssertEnabled(CommandBar.Cmd.InvertSelection, true);

                    // A stale/programmatically restored file selection must not
                    // replace the folder selected by the user in the tree.
                    if (nativeView) host.SelectAll();
                    else list.Items.Cast<ListViewItem>().Single(item => item.Tag as string == file).Selected = true;
                    await WaitUntilAsync(() => Menu(CommandBar.Cmd.SelectNone).Enabled);
                    AssertEnabled(CommandBar.Cmd.SelectNone, true);
                    if (nativeView) AssertEnabled(CommandBar.Cmd.SelectAll, false);
                    bar.Focus();
                    Menu(CommandBar.Cmd.Copy).PerformClick();
                    Assert.Equal(folder.FullName, Assert.Single(Clipboard.GetFileDropList().Cast<string>()));
                    AssertEnabled(CommandBar.Cmd.Paste, true);
                    Menu(CommandBar.Cmd.CopyPaths).PerformClick();
                    Assert.Equal(folder.FullName, Clipboard.GetText());
                    AssertEnabled(CommandBar.Cmd.Paste, false);
                    await thread.InvokeAsync(() =>
                    {
                        byte[] savedKeyboard = new byte[256];
                        Assert.True(NativeMethods.GetKeyboardState(savedKeyboard));
                        var controlPressed = new byte[256];
                        controlPressed[(int)Keys.ControlKey] = 0x80;
                        try
                        {
                            Assert.True(NativeMethods.SetKeyboardState(controlPressed));
                            var copyKey = Message.Create(tree, 0x0100, (IntPtr)Keys.C, (IntPtr)1);
                            Assert.True(host.PreFilterMessage(ref copyKey));
                        }
                        finally { NativeMethods.SetKeyboardState(savedKeyboard); }
                    });
                    await WaitUntilAsync(() => Clipboard.ContainsFileDropList());
                    Assert.Equal(folder.FullName, Assert.Single(Clipboard.GetFileDropList().Cast<string>()));
                    Menu(CommandBar.Cmd.Cut).PerformClick();
                    Assert.Equal(folder.FullName, Assert.Single(Clipboard.GetFileDropList().Cast<string>()));
                    AssertEnabled(CommandBar.Cmd.Paste, true);
                    Menu(CommandBar.Cmd.Delete).PerformClick();
                    Assert.Equal(folder.FullName, Assert.Single(deleteTargets!));
                    Assert.True(File.Exists(file)); // Confirmation was cancelled.

                    Menu(CommandBar.Cmd.Rename).PerformClick();
                    IntPtr editor = IntPtr.Zero;
                    await thread.InvokeAsync(() => editor = NativeMethods.SendMessageI(tree,
                        0x110F /* TVM_GETEDITCONTROL */, IntPtr.Zero, IntPtr.Zero));
                    Assert.NotEqual(IntPtr.Zero, editor);
                    await thread.InvokeAsync(() => NativeMethods.SendMessageI(tree,
                        0x1116 /* TVM_ENDEDITLABELNOW */, (IntPtr)1, IntPtr.Zero));

                    var history = new List<ShellHistoryAction>();
                    panel.HistoryRequested += (_, action) => history.Add(action);
                    panel.SetHistoryState(new(new(true, "Undo Copy"), new(false, "Redo")));
                    AssertEnabled(CommandBar.Cmd.Undo, true);
                    AssertEnabled(CommandBar.Cmd.Redo, false);
                    Menu(CommandBar.Cmd.Undo).PerformClick();
                    panel.SetHistoryState(new(new(false, "Undo"), new(true, "Redo Copy")));
                    AssertEnabled(CommandBar.Cmd.Undo, false);
                    AssertEnabled(CommandBar.Cmd.Redo, true);
                    Menu(CommandBar.Cmd.Redo).PerformClick();
                    Assert.Equal(new[] { ShellHistoryAction.Undo, ShellHistoryAction.Redo }, history);

                    if (nativeView)
                    {
                        host.FocusFromTab(navigationTree: false);
                        await WaitUntilAsync(() => host.GetNavigationCommandSelectionSnapshot() is null);
                        host.SelectNone();
                    }
                    else
                    {
                        if (keyboard) list.Focus();
                        else typeof(Control).GetMethod("OnMouseDown", System.Reflection.BindingFlags.Instance
                                | System.Reflection.BindingFlags.NonPublic)!.Invoke(list,
                                [new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)]);
                        Assert.Null(host.GetNavigationCommandSelectionSnapshot());
                        list.SelectedIndices.Clear();
                    }
                    panel.PollPath();
                    await WaitUntilAsync(() => !Menu(CommandBar.Cmd.Copy).Enabled);
                    AssertEnabled(CommandBar.Cmd.Delete, false);
                }
                finally
                {
                    ClipboardCutState.Clear();
                    if (previousClipboard is not null) Clipboard.SetDataObject(previousClipboard, copy: true);
                    else Clipboard.Clear();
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

    [Theory]
    [InlineData(0, 3, 1)]
    [InlineData(0, 4, 0)]
    [InlineData(0, 5, 0)]
    [InlineData(0, 5, 1)]
    [InlineData(1, 3, 1)]
    [InlineData(1, 4, 0)]
    [InlineData(1, 5, 1)]
    [InlineData(2, 3, 1)]
    [InlineData(2, 5, 0)]
    [InlineData(3, 3, 1)]
    [InlineData(3, 4, 1)]
    public async Task FinishedOperation_NotifiesOnceAfterOperationHostRemovesRequestFile(
        int kind, int status, int completedItems)
    {
        string operationsDirectory = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.CompletedFilterOperation.Tests",
            Guid.NewGuid().ToString("N"));
        string? previousDirectory = Environment.GetEnvironmentVariable(
            FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(
            FileOperationStore.DirectoryOverrideEnvironmentVariable,
            operationsDirectory);

        try
        {
            await RunOnStaFormAsync(_ =>
            {
                using var manager = new OperationManager(() => null);
                Guid id = Guid.NewGuid();
                string source = @"C:\Viewed\selected.txt";
                var request = new FileOperationRequest
                {
                    Id = id,
                    Kind = (FileOperationKind)kind,
                    Sources = [source],
                    Destination = kind is 0 or 1 ? @"C:\Destination" : null,
                };
                var queued = new FileOperationState
                {
                    Id = id,
                    Kind = request.Kind,
                    Status = FileOperationStatus.Queued,
                };
                var completed = new FileOperationState
                {
                    Id = id,
                    Kind = request.Kind,
                    Status = (FileOperationStatus)status,
                    CompletedItems = completedItems,
                };
                var states = GetField<Dictionary<Guid, FileOperationState>>(
                    manager, "_states");
                var requests = GetField<Dictionary<Guid, FileOperationRequest>>(
                    manager, "_requests");
                states[id] = queued;
                requests[id] = request;
                FileOperationStore.WriteState(completed);
                Assert.False(File.Exists(FileOperationStore.RequestPath(id)));

                FileOperationRequest? notified = null;
                FileOperationState? notifiedState = null;
                int notifications = 0;
                manager.OperationFinished += (finished, state) =>
                {
                    notified = finished;
                    notifiedState = state;
                    notifications++;
                };
                var refresh = typeof(OperationManager)
                    .GetMethod("RefreshStates",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic)!;
                refresh.Invoke(manager, null);
                refresh.Invoke(manager, null);

                Assert.Same(request, notified);
                Assert.NotNull(notifiedState);
                Assert.Equal(completed.Status, notifiedState.Status);
                Assert.Equal(completedItems, notifiedState.CompletedItems);
                Assert.Equal(1, notifications);
                Assert.False(states.ContainsKey(id));
                return Task.CompletedTask;
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                FileOperationStore.DirectoryOverrideEnvironmentVariable,
                previousDirectory);
            if (Directory.Exists(operationsDirectory))
                Directory.Delete(operationsDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task NavigationTreeF2_OpensSelectedFolderEditorFromTreeAndPane()
    {
        // AppData is hidden by default in the native navigation tree. Use a
        // visible workspace folder so the test can select the folder it renames.
        string projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        DirectoryInfo folder = Directory.CreateDirectory(Path.Combine(projectRoot, "tmp",
            $"navigation-rename-{Guid.NewGuid():N}"));
        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder.FullName]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                ExplorerHost host = GetField<List<ExplorerHost>>(panel, "_hosts")[0];
                BrowserThread browserThread = GetField<BrowserThread>(host, "_browserThread");
                await host.RestoreNavigationPaneForStartupAsync(folder.FullName);
                var findWindow = typeof(ExplorerHost).GetMethod("FindDescendant",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                var getSelectedPath = typeof(ExplorerHost).GetMethod("GetSelectedNavigationPath",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                string? selectedPath = null;
                for (int attempt = 0; attempt < 40; attempt++)
                {
                    await browserThread.InvokeAsync(() =>
                        selectedPath = (string?)getSelectedPath.Invoke(host, null));
                    if (ExplorerHost.PathsReferToSameFolder(selectedPath, folder.FullName)) break;
                    await Task.Delay(100);
                }
                Assert.True(ExplorerHost.PathsReferToSameFolder(selectedPath, folder.FullName),
                    $"Expected tree folder '{folder.FullName}', selected '{selectedPath}'.");

                await browserThread.InvokeAsync(() =>
                {
                    IntPtr tree = (IntPtr)findWindow.Invoke(null, [host.Handle, "SysTreeView32"])!;
                    IntPtr pane = (IntPtr)findWindow.Invoke(null, [host.Handle, "NamespaceTreeControl"])!;
                    IntPtr sharedView = (IntPtr)findWindow.Invoke(null, [host.Handle, "DirectUIHWND"])!;
                    Assert.NotEqual(IntPtr.Zero, tree);
                    Assert.NotEqual(IntPtr.Zero, pane);
                    Assert.NotEqual(IntPtr.Zero, sharedView);
                    var rememberedTarget = typeof(ExplorerHost).GetField("_navigationDeleteTargetPath",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    byte[] originalKeyboard = new byte[256];
                    Assert.True(NativeMethods.GetKeyboardState(originalKeyboard));
                    try
                    {
                        Assert.True(NativeMethods.SetKeyboardState(new byte[256]));
                        foreach (IntPtr target in new[] { tree, pane, sharedView })
                        {
                            // Folder loading can transfer focus to DirectUI after
                            // the tree click has remembered its selected path.
                            if (target == sharedView)
                                rememberedTarget.SetValue(host, folder.FullName);
                            NativeMethods.SetFocus(target);
                            var key = Message.Create(target, 0x0100 /* WM_KEYDOWN */,
                                (IntPtr)Keys.F2, (IntPtr)1);
                            if (!host.PreFilterMessage(ref key))
                                NativeMethods.SendMessageI(target, (uint)key.Msg, key.WParam, key.LParam);
                            IntPtr editor = NativeMethods.SendMessageI(tree,
                                0x110F /* TVM_GETEDITCONTROL */, IntPtr.Zero, IntPtr.Zero);
                            Assert.NotEqual(IntPtr.Zero, editor);
                            Assert.True(NativeMethods.IsWindowVisible(editor));
                            var repeatedKey = Message.Create(editor, 0x0100,
                                (IntPtr)Keys.F2, (IntPtr)1);
                            if (!host.PreFilterMessage(ref repeatedKey))
                                NativeMethods.SendMessageI(editor, (uint)repeatedKey.Msg,
                                    repeatedKey.WParam, repeatedKey.LParam);
                            Assert.Equal(editor, NativeMethods.SendMessageI(tree,
                                0x110F /* TVM_GETEDITCONTROL */, IntPtr.Zero, IntPtr.Zero));
                            NativeMethods.SendMessageI(tree, 0x1116 /* TVM_ENDEDITLABELNOW */,
                                (IntPtr)1, IntPtr.Zero);
                        }

                        // Explicit file-view input ends the tree association.
                        rememberedTarget.SetValue(host, folder.FullName);
                        NativeMethods.SetFocus(sharedView);
                        var fileInput = Message.Create(sharedView, 0x0100,
                            (IntPtr)Keys.Right, (IntPtr)1);
                        host.PreFilterMessage(ref fileInput);
                        Assert.Null(rememberedTarget.GetValue(host));
                        var fileRename = Message.Create(sharedView, 0x0100,
                            (IntPtr)Keys.F2, (IntPtr)1);
                        host.PreFilterMessage(ref fileRename);
                        Assert.Equal(IntPtr.Zero, NativeMethods.SendMessageI(tree,
                            0x110F /* TVM_GETEDITCONTROL */, IntPtr.Zero, IntPtr.Zero));

                        // A stale remembered path must not rename another tree item.
                        rememberedTarget.SetValue(host, folder.Parent!.FullName);
                        host.PreFilterMessage(ref fileRename);
                        Assert.Equal(IntPtr.Zero, NativeMethods.SendMessageI(tree,
                            0x110F /* TVM_GETEDITCONTROL */, IntPtr.Zero, IntPtr.Zero));
                    }
                    finally { NativeMethods.SetKeyboardState(originalKeyboard); }
                });
                Assert.True(folder.Exists);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NavigationTreeDelete_UsesSelectedFolderFromTreeAndPane(
        bool permanently)
    {
        string projectRoot = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", ".."));
        string folder = Path.Combine(projectRoot, "tmp",
            $"nav-delete-test-{Guid.NewGuid():N}");
        string operationDirectory = Path.Combine(projectRoot, "tmp",
            $"nav-delete-operations-{Guid.NewGuid():N}");
        string? previousOperationDirectory = Environment.GetEnvironmentVariable(
            FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(
            FileOperationStore.DirectoryOverrideEnvironmentVariable,
            operationDirectory);
        Directory.CreateDirectory(folder);

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                FileOperationKind? requestedKind = null;
                IReadOnlyList<string>? requestedPaths = null;
                using var manager = new OperationManager(
                    () => null,
                    (kind, paths) =>
                    {
                        requestedKind = kind;
                        requestedPaths = paths;
                        return false;
                    });
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
    
                ExplorerHost host = GetField<List<ExplorerHost>>(panel, "_hosts")[0];
                BrowserThread browserThread = GetField<BrowserThread>(host,
                    "_browserThread");
                var getSelectedPath = typeof(ExplorerHost).GetMethod(
                    "GetSelectedNavigationPath",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!;
                string? selectedPath = null;
                await host.RestoreNavigationPaneForStartupAsync(folder);
                for (int attempt = 0; attempt < 40; attempt++)
                {
                    await browserThread.InvokeAsync(() =>
                        selectedPath = (string?)getSelectedPath.Invoke(host, null));
                    if (ExplorerHost.PathsReferToSameFolder(selectedPath, folder))
                        break;
                    await Task.Delay(250);
                }
    
                Assert.True(ExplorerHost.PathsReferToSameFolder(selectedPath, folder),
                    $"Navigation selection was '{selectedPath ?? "<none>"}'.");
    
                var findTree = typeof(ExplorerHost).GetMethod("FindDescendant",
                    System.Reflection.BindingFlags.Static
                    | System.Reflection.BindingFlags.NonPublic)!;
                IntPtr treeHandle = (IntPtr)findTree.Invoke(null,
                    [host.Handle, "SysTreeView32"])!;
                Assert.NotEqual(IntPtr.Zero, treeHandle);
                string? pathAtSelectedTreeItem = null;
                IntPtr hitTreeItem = IntPtr.Zero;
                Rectangle selectedTreeBounds = Rectangle.Empty;
                Point selectedTreeClientPoint = Point.Empty;
                NativeMethods.RECT treeClientBounds = default;
                await browserThread.InvokeAsync(() =>
                {
                    Assert.True(NativeMethods.GetClientRect(treeHandle,
                        out treeClientBounds));
                    IntPtr selectedItem = NativeMethods.SendMessageI(treeHandle,
                        NativeMethods.TVM_GETNEXTITEM,
                        (IntPtr)NativeMethods.TVGN_CARET, IntPtr.Zero);
                    Assert.NotEqual(IntPtr.Zero, selectedItem);
                    IntPtr rectangleBuffer = System.Runtime.InteropServices.Marshal
                        .AllocHGlobal(System.Runtime.InteropServices.Marshal
                            .SizeOf<NativeMethods.RECT>());
                    try
                    {
                        System.Runtime.InteropServices.Marshal.WriteIntPtr(
                            rectangleBuffer, selectedItem);
                        Assert.NotEqual(IntPtr.Zero, NativeMethods.SendMessageI(
                            treeHandle, 0x1104 /* TVM_GETITEMRECT */,
                            (IntPtr)1, rectangleBuffer));
                        NativeMethods.RECT itemBounds = System.Runtime.InteropServices
                            .Marshal.PtrToStructure<NativeMethods.RECT>(rectangleBuffer);
                        selectedTreeBounds = Rectangle.FromLTRB(itemBounds.Left,
                            itemBounds.Top, itemBounds.Right, itemBounds.Bottom);
                        var point = new NativeMethods.POINT(
                            (itemBounds.Left
                                + Math.Min(itemBounds.Right, treeClientBounds.Right)) / 2,
                            (itemBounds.Top + itemBounds.Bottom) / 2);
                        selectedTreeClientPoint = new Point(point.x, point.y);
                        var hit = new NativeMethods.TVHITTESTINFO { pt = point };
                        IntPtr hitBuffer = System.Runtime.InteropServices.Marshal
                            .AllocHGlobal(System.Runtime.InteropServices.Marshal
                                .SizeOf<NativeMethods.TVHITTESTINFO>());
                        try
                        {
                            System.Runtime.InteropServices.Marshal.StructureToPtr(
                                hit, hitBuffer, false);
                            hitTreeItem = NativeMethods.SendMessageI(treeHandle,
                                NativeMethods.TVM_HITTEST, IntPtr.Zero, hitBuffer);
                        }
                        finally
                        {
                            System.Runtime.InteropServices.Marshal.FreeHGlobal(
                                hitBuffer);
                        }
                        Assert.True(NativeMethods.ClientToScreen(treeHandle, ref point));
                        var getPathAtPoint = typeof(ExplorerHost).GetMethod(
                            "GetNavigationPathAtScreenPoint",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic)!;
                        pathAtSelectedTreeItem = (string?)getPathAtPoint.Invoke(host,
                            [new Point(point.x, point.y)]);
                    }
                    finally
                    {
                        System.Runtime.InteropServices.Marshal.FreeHGlobal(
                            rectangleBuffer);
                    }
                });
                Assert.True(ExplorerHost.PathsReferToSameFolder(
                        pathAtSelectedTreeItem, folder),
                    $"Navigation hit resolved '{pathAtSelectedTreeItem ?? "<none>"}'; "
                    + $"tree hit={hitTreeItem}, bounds={selectedTreeBounds}, "
                    + $"client={treeClientBounds.Right}x{treeClientBounds.Bottom}.");
                var isNavigationPane = typeof(ExplorerHost).GetMethod(
                    "IsInNavigationPane",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!;
                bool treeIsInNavigationPane = false;
                await browserThread.InvokeAsync(() =>
                    treeIsInNavigationPane = (bool)isNavigationPane.Invoke(host,
                        [treeHandle])!);
                Assert.True(treeIsInNavigationPane);
                await browserThread.InvokeAsync(() =>
                {
                    byte[] keyboardState = new byte[256];
                    Assert.True(NativeMethods.GetKeyboardState(keyboardState));
                    foreach (Keys modifier in new[]
                    {
                        Keys.ShiftKey, Keys.LShiftKey, Keys.RShiftKey,
                        Keys.ControlKey, Keys.LControlKey, Keys.RControlKey,
                        Keys.Menu, Keys.LMenu, Keys.RMenu,
                    })
                        keyboardState[(int)modifier] &= 0x7F;
                    Assert.True(NativeMethods.SetKeyboardState(keyboardState));
                    NativeMethods.SetFocus(treeHandle);
                    var keyMessage = Message.Create(treeHandle, 0x0100,
                        (IntPtr)Keys.Delete, IntPtr.Zero);
                    Assert.True(host.PreFilterMessage(ref keyMessage),
                        $"Tree delete was not routed; modifiers={Control.ModifierKeys}, "
                        + $"focus=0x{NativeMethods.GetFocus().ToInt64():X}.");
                });
                await WaitUntilAsync(() => requestedPaths is not null);
                Assert.Equal(FileOperationKind.Delete, requestedKind);
                Assert.Equal([folder], requestedPaths);
    
                requestedKind = null;
                requestedPaths = null;
                IntPtr navigationPaneHandle = (IntPtr)findTree.Invoke(null,
                    [host.Handle, "NamespaceTreeControl"])!;
                Assert.NotEqual(IntPtr.Zero, navigationPaneHandle);
                await browserThread.InvokeAsync(() =>
                {
                    var keyMessage = Message.Create(navigationPaneHandle, 0x0100,
                        (IntPtr)Keys.Delete, IntPtr.Zero);
                    Assert.True(host.PreFilterMessage(ref keyMessage));
                });
                await WaitUntilAsync(() => requestedPaths is not null);
                Assert.Equal(FileOperationKind.Delete, requestedKind);
                Assert.Equal([folder], requestedPaths);
    
                requestedKind = null;
                requestedPaths = null;
                await browserThread.InvokeAsync(() =>
                {
                    byte[] originalState = new byte[256];
                    Assert.True(NativeMethods.GetKeyboardState(originalState));
                    byte[] shiftedState = (byte[])originalState.Clone();
                    shiftedState[(int)Keys.ShiftKey] |= 0x80;
                    Assert.True(NativeMethods.SetKeyboardState(shiftedState));
                    try
                    {
                        var keyMessage = Message.Create(navigationPaneHandle, 0x0100,
                            (IntPtr)Keys.Delete, IntPtr.Zero);
                        Assert.True(host.PreFilterMessage(ref keyMessage));
                    }
                    finally
                    {
                        NativeMethods.SetKeyboardState(originalState);
                    }
                });
                await WaitUntilAsync(() => requestedPaths is not null);
                Assert.Equal(FileOperationKind.DeletePermanently, requestedKind);
                Assert.Equal([folder], requestedPaths);
    
                object navigationHook = GetField<object>(host,
                    "_navigationTreeContextMenuHook");
                object treeKeyHook = navigationHook.GetType().GetField(
                    "_treeKeyHook",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!.GetValue(navigationHook)!;
                foreach ((object hook, IntPtr handle) in new[]
                         {
                             (treeKeyHook, treeHandle),
                             (navigationHook, navigationPaneHandle),
                         })
                {
                    requestedKind = null;
                    requestedPaths = null;
                    var windowProcedure = hook.GetType().GetMethod("WndProc",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic)!;
                    await browserThread.InvokeAsync(() =>
                    {
                        object[] arguments =
                        [Message.Create(handle, 0x0100,
                            (IntPtr)Keys.Delete, IntPtr.Zero)];
                        windowProcedure.Invoke(hook, arguments);
                    });
                    await WaitUntilAsync(() => requestedPaths is not null);
                    Assert.Equal(FileOperationKind.Delete, requestedKind);
                    Assert.Equal([folder], requestedPaths);
                }

                IntPtr fileViewHandle = (IntPtr)findTree.Invoke(null,
                    [host.Handle, "SHELLDLL_DefView"])!;
                Assert.NotEqual(IntPtr.Zero, fileViewHandle);
                IntPtr directUiHandle = (IntPtr)findTree.Invoke(null,
                    [host.Handle, "DirectUIHWND"])!;
                Assert.NotEqual(IntPtr.Zero, directUiHandle);
                var rememberedTargetField = typeof(ExplorerHost).GetField(
                    "_navigationDeleteTargetPath",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!;
                requestedKind = null;
                requestedPaths = null;
                await browserThread.InvokeAsync(() =>
                {
                    int clickCoordinates = unchecked((ushort)selectedTreeClientPoint.X)
                        | (unchecked((ushort)selectedTreeClientPoint.Y) << 16);
                    var navigationClick = Message.Create(treeHandle, 0x0201,
                        IntPtr.Zero, (IntPtr)clickCoordinates);
                    host.PreFilterMessage(ref navigationClick);
                    Assert.True(ExplorerHost.PathsReferToSameFolder(
                        (string?)rememberedTargetField.GetValue(host), folder));
                    byte[] originalState = new byte[256];
                    Assert.True(NativeMethods.GetKeyboardState(originalState));
                    byte[] shiftedState = (byte[])originalState.Clone();
                    shiftedState[(int)Keys.ShiftKey] |= 0x80;
                    Assert.True(NativeMethods.SetKeyboardState(shiftedState));
                    try
                    {
                        var keyMessage = Message.Create(directUiHandle, 0x0100,
                            (IntPtr)Keys.Delete, IntPtr.Zero);
                        Assert.True(host.PreFilterMessage(ref keyMessage));
                    }
                    finally
                    {
                        NativeMethods.SetKeyboardState(originalState);
                    }
                });
                await WaitUntilAsync(() => requestedPaths is not null);
                Assert.Equal(FileOperationKind.DeletePermanently, requestedKind);
                Assert.Equal([folder], requestedPaths);
                Assert.True(ExplorerHost.PathsReferToSameFolder(
                    host.GetCurrentPath(), folder));
                Assert.True(Directory.Exists(folder));

                await browserThread.InvokeAsync(() =>
                {
                    rememberedTargetField.SetValue(host, folder);
                    var mouseMessage = Message.Create(fileViewHandle, 0x0201,
                        IntPtr.Zero, IntPtr.Zero);
                    host.PreFilterMessage(ref mouseMessage);
                    Assert.Null(rememberedTargetField.GetValue(host));

                    rememberedTargetField.SetValue(host, folder);
                    var keyMessage = Message.Create(directUiHandle, 0x0100,
                        (IntPtr)Keys.Right, IntPtr.Zero);
                    host.PreFilterMessage(ref keyMessage);
                    Assert.Null(rememberedTargetField.GetValue(host));
                });
    
                manager.Dispose();
                await File.WriteAllTextAsync(Path.Combine(folder, "child.txt"), "delete me");
                FileOperationKind expectedKind = permanently
                    ? FileOperationKind.DeletePermanently
                    : FileOperationKind.Delete;
                IReadOnlyList<string>? liveDeletePaths = null;
                FileOperationState? startedOperation = null;
                using var deletingManager = new OperationManager(
                    () => null,
                    (kind, paths) =>
                    {
                        liveDeletePaths = paths;
                        return kind == expectedKind
                            && paths.Count == 1
                            && ExplorerHost.PathsReferToSameFolder(paths[0], folder);
                    });
                deletingManager.OperationsChanged += (_, _) =>
                    startedOperation ??= deletingManager.ActiveOperations
                        .Where(state => state.Kind == expectedKind)
                        .OrderByDescending(state => state.CreatedUtc)
                        .FirstOrDefault();
                await browserThread.InvokeAsync(() =>
                {
                    int clickCoordinates = unchecked((ushort)selectedTreeClientPoint.X)
                        | (unchecked((ushort)selectedTreeClientPoint.Y) << 16);
                    var navigationClick = Message.Create(treeHandle, 0x0201,
                        IntPtr.Zero, (IntPtr)clickCoordinates);
                    host.PreFilterMessage(ref navigationClick);
                    Assert.True(ExplorerHost.PathsReferToSameFolder(
                        (string?)rememberedTargetField.GetValue(host), folder));
                    byte[] originalState = new byte[256];
                    Assert.True(NativeMethods.GetKeyboardState(originalState));
                    byte[] shiftedState = (byte[])originalState.Clone();
                    if (permanently)
                        shiftedState[(int)Keys.ShiftKey] |= 0x80;
                    Assert.True(NativeMethods.SetKeyboardState(shiftedState));
                    try
                    {
                        var keyMessage = Message.Create(directUiHandle, 0x0100,
                            (IntPtr)Keys.Delete, IntPtr.Zero);
                        Assert.True(host.PreFilterMessage(ref keyMessage));
                    }
                    finally
                    {
                        NativeMethods.SetKeyboardState(originalState);
                    }
                });
                await WaitUntilAsync(() => liveDeletePaths is not null);
                Assert.Equal([folder], liveDeletePaths);
                await WaitUntilAsync(() => startedOperation is not null);
                Assert.True(ExplorerHost.PathsReferToSameFolder(
                    host.GetCurrentPath(), Path.GetDirectoryName(folder)),
                    $"The shell view remained in '{host.GetCurrentPath()}' "
                    + $"while deleting '{folder}'.");
                Assert.NotNull(startedOperation);
                FileOperationState? finishedOperation = null;
                for (int attempt = 0; attempt < 60; attempt++)
                {
                    finishedOperation = FileOperationStore.TryReadState(
                        FileOperationStore.StatePath(startedOperation.Id));
                    if (finishedOperation?.IsTerminal == true)
                        break;
                    await Task.Delay(200);
                }
                Assert.False(Directory.Exists(folder),
                    $"Delete operation {startedOperation.Id:N} at {FileOperationStore.DirectoryPath}: "
                    + $"status={finishedOperation?.Status}, result={finishedOperation?.Result}, "
                    + $"error={finishedOperation?.Error}, stage={finishedOperation?.FailureStage}, "
                    + $"aborted={finishedOperation?.Aborted}.");
                Assert.Equal(FileOperationStatus.Completed, finishedOperation?.Status);
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                FileOperationStore.DirectoryOverrideEnvironmentVariable,
                previousOperationDirectory);
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            if (Directory.Exists(operationDirectory))
                Directory.Delete(operationDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task SortFoldersWithFilesByName_AppliesToDetailsAndFilter()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            $"MultiExplorer-name-sort-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(folder, "mix-b-folder"));
        await File.WriteAllTextAsync(Path.Combine(folder, "mix-a.txt"), "test");

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));

                var details = GetField<ManagedDetailsListView>(panel,
                    "_managedDetailsListView");
                Assert.True(details.Visible);
                Assert.Equal(ManagedDetailsSortColumn.DateModified, details.SortColumn);
                Assert.False(details.IsSortAscending);
                details.SetSortState("Name", ascending: true);
                string displayedFile = panel.GetTabHost(0).FileExtensionsVisible ? "mix-a.txt" : "mix-a";
                Assert.Equal(["mix-b-folder", displayedFile],
                    details.Items.Cast<ListViewItem>()
                        .Select(static item => item.Text));

                panel.SetSortFoldersWithFilesByName(true);
                Assert.Equal([displayedFile, "mix-b-folder"],
                    details.Items.Cast<ListViewItem>()
                        .Select(static item => item.Text));

                TextBox filterTextBox = GetField<TextBox>(panel,
                    "_filterTextBox");
                ListView filterList = GetField<ListView>(panel,
                    "_filterListView");
                filterTextBox.Text = "mix";
                await WaitUntilAsync(() => filterList.VirtualListSize == 2);
                Assert.Equal(["mix-a.txt", "mix-b-folder"],
                    GetFilterNames(filterList));
                filterList.Items[0].Selected = true;

                panel.SetSortFoldersWithFilesByName(false);
                Assert.Equal(["mix-b-folder", "mix-a.txt"],
                    GetFilterNames(filterList));
                Assert.Equal(Path.Combine(folder, "mix-a.txt"),
                    GetSelectedFilterPath(filterList));
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NetworkTypeHeaderClick_SkipsSortOnlyForFolderOnlyView(
        bool includeFile)
    {
        string folder = Path.Combine(Path.GetTempPath(),
            $"MultiExplorer-network-type-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(folder, "z-folder"));
        Directory.CreateDirectory(Path.Combine(folder, "a-folder"));
        if (includeFile)
            await File.WriteAllTextAsync(Path.Combine(folder, "report.txt"), "test");

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                form.ClientSize = new Size(1600, 700);
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));

                ExplorerHost host = GetField<List<ExplorerHost>>(panel, "_hosts")[0];
                Assert.NotNull(await host.GetCurrentShellSortColumnAsync());
                BrowserThread thread = GetField<BrowserThread>(host, "_browserThread");
                await WaitUntilAsync(() => thread.Invoke(() =>
                {
                    var browser = GetField<NativeMethods.IExplorerBrowser>(
                        host, "_browser");
                    Guid id = typeof(NativeMethods.IFolderView2).GUID;
                    if (browser.GetCurrentView(ref id, out IntPtr pointer) < 0
                        || pointer == IntPtr.Zero)
                        return false;
                    try
                    {
                        var view = (NativeMethods.IFolderView2)System.Runtime
                            .InteropServices.Marshal.GetObjectForIUnknown(pointer);
                        return view.ItemCount(0, out int count) >= 0
                            && count == (includeFile ? 3 : 2);
                    }
                    finally { System.Runtime.InteropServices.Marshal.Release(pointer); }
                }));
                Assert.Equal(!includeFile,
                    thread.Invoke(host.CurrentShellViewContainsOnlyFolders));

                // Exercise the native header itself, without the managed list
                // covering its accessible hit-test surface.
                typeof(PanelView).GetField("_managedDetailsOverlaySuppressed",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(panel, true);
                GetField<ManagedDetailsListView>(panel, "_managedDetailsListView").Visible = false;

                await host.AutoSizeDetailsColumnsAsync();

                IntPtr fileView = IntPtr.Zero;
                NativeMethods.EnumChildWindows(host.Handle, (window, _) =>
                {
                    var name = new System.Text.StringBuilder(64);
                    var parent = new System.Text.StringBuilder(64);
                    NativeMethods.GetClassName(window, name, name.Capacity);
                    NativeMethods.GetClassName(NativeMethods.GetParent(window),
                        parent, parent.Capacity);
                    if (name.ToString() == "DirectUIHWND"
                        && parent.ToString() == "SHELLDLL_DefView")
                        fileView = window;
                    return true;
                }, IntPtr.Zero);
                Assert.NotEqual(IntPtr.Zero, fileView);
                Assert.True(NativeMethods.GetWindowRect(fileView, out var bounds));

                NativeMethods.POINT typePoint = default;
                bool foundType = false;
                for (int x = 0; x < bounds.Right - bounds.Left; x += 8)
                {
                    var candidate = new NativeMethods.POINT(
                        bounds.Left + x, bounds.Top + 10);
                    if (!ExplorerHost.IsTypeColumnHeaderAt(fileView, candidate))
                        continue;
                    typePoint = candidate;
                    foundType = true;
                    break;
                }
                Assert.True(foundType, "The native Type header was not found.");
                Assert.True(NativeMethods.ScreenToClient(fileView, ref typePoint));
                int packedPoint = (typePoint.y << 16) | (typePoint.x & 0xFFFF);

                bool suppressed = thread.Invoke(() =>
                {
                    var flags = System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic;
                    var pathField = typeof(ExplorerHost).GetField("_currentPath", flags)!;
                    var statusField = typeof(ExplorerHost).GetField(
                        "_networkPathStatus", flags)!;
                    object? previousPath = pathField.GetValue(host);
                    object? previousStatus = statusField.GetValue(host);
                    try
                    {
                        pathField.SetValue(host, @"\\test\share");
                        statusField.SetValue(host, NetworkPathStatus.Available);
                        Message click = Message.Create(fileView, 0x0201,
                            IntPtr.Zero, new IntPtr(packedPoint));
                        bool handled = host.PreFilterMessage(ref click);
                        if (handled)
                        {
                            Message release = Message.Create(fileView, 0x0202,
                                IntPtr.Zero, new IntPtr(packedPoint));
                            Assert.True(host.PreFilterMessage(ref release));
                        }
                        return handled;
                    }
                    finally
                    {
                        pathField.SetValue(host, previousPath);
                        statusField.SetValue(host, previousStatus);
                    }
                });
                Assert.Equal(!includeFile, suppressed);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(Keys.Space, Keys.Control, true)]
    [InlineData(Keys.Space, Keys.None, false)]
    [InlineData(Keys.Space, Keys.Control | Keys.Shift, false)]
    [InlineData(Keys.Enter, Keys.Control, false)]
    public void FilterQuickLookShortcut_RequiresCtrlSpaceOnly(
        Keys keyCode, Keys modifiers, bool expected)
    {
        Assert.Equal(expected,
            PanelView.IsFilterQuickLookShortcut(keyCode, modifiers));
    }

    [Fact]
    public void CtrlSpace_ClosesTheActiveFilterAndSuppressesTheSpaceCharacter()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var panel = new PanelView();
                var managedList = GetField<ManagedDetailsListView>(panel,
                    "_managedDetailsListView");
                var filterTextBox = GetField<TextBox>(panel, "_filterTextBox");
                var filterListView = GetField<ListView>(panel, "_filterListView");

                typeof(ManagedDetailsListView)
                    .GetMethod("OnKeyPress",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(managedList, [new KeyPressEventArgs('r')]);

                var keyDown = new KeyEventArgs(Keys.Control | Keys.Space);
                typeof(PanelView)
                    .GetMethod("OnFilterTextBoxKeyDown",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(panel, [filterTextBox, keyDown]);

                Assert.Empty(filterTextBox.Text);
                Assert.False(filterListView.Visible);
                Assert.True(keyDown.Handled);
                Assert.True(keyDown.SuppressKeyPress);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }

    [Fact]
    public void ManagedDetailsBackspace_RequestsParentNavigation()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var list = new ManagedDetailsListView();
                CommandBar.Cmd? requested = null;
                list.CommandRequested += (_, command) => requested = command;
                var key = new KeyEventArgs(Keys.Back);

                typeof(ManagedDetailsListView)
                    .GetMethods(
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic)
                    .Single(method => method.Name == "OnKeyDown"
                        && method.GetParameters().Length == 2)
                    .Invoke(list, [list, key]);

                Assert.Equal(CommandBar.Cmd.GoToParent, requested);
                Assert.True(key.SuppressKeyPress);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }

    [Fact]
    public void ManagedDetailsTyping_UpdatesThePanelFilterText()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var panel = new PanelView();
                var managedList = GetField<ManagedDetailsListView>(panel,
                    "_managedDetailsListView");
                var filterTextBox = GetField<TextBox>(panel, "_filterTextBox");
                var keyPress = new KeyPressEventArgs('r');

                typeof(ManagedDetailsListView)
                    .GetMethod("OnKeyPress",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(managedList, [keyPress]);

                Assert.Equal("r", filterTextBox.Text);
                Assert.True(keyPress.Handled);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }

    [Fact]
    public void ClickingTheManagedFileList_ActivatesItsPaneAgain()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var panel = new PanelView();
                ManagedDetailsListView list =
                    GetField<ManagedDetailsListView>(panel,
                        "_managedDetailsListView");
                int activations = 0;
                panel.FocusReceived += (_, _) => activations++;
                typeof(Control).GetMethod("OnMouseDown",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(list, [new MouseEventArgs(
                        MouseButtons.Left, 1, 10, 10, 0)]);
                Assert.Equal(1, activations);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }

    [Fact]
    public async Task FilteredList_DropsOnFoldersFilesAndBlankSpace()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.FilterDrop.Tests", Guid.NewGuid().ToString("N"));
        string viewedFolder = Path.Combine(root, "viewed");
        string targetFolder = Path.Combine(viewedFolder, "match-folder");
        string sourceFile = Path.Combine(root, "source.txt");
        Directory.CreateDirectory(targetFolder);
        await File.WriteAllTextAsync(sourceFile, "source");
        await File.WriteAllTextAsync(
            Path.Combine(viewedFolder, "match-file.txt"), "target");

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([viewedFolder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));

                TextBox filterTextBox = GetField<TextBox>(panel,
                    "_filterTextBox");
                ListView filterList = GetField<ListView>(panel,
                    "_filterListView");
                filterTextBox.Text = "match";
                await WaitUntilAsync(() => filterList.Visible
                    && filterList.VirtualListSize == 2);
                Assert.True(filterList.AllowDrop);

                var files = new StringCollection { sourceFile };
                var data = new DataObject();
                data.SetFileDropList(files);
                var resolve = typeof(PanelView).GetMethod(
                    "TryResolveFilterDrop",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!;

                void AssertDestination(int index, string expected, int keyState,
                    DragDropEffects expectedEffect)
                {
                    Rectangle row = filterList.GetItemRect(index);
                    Point screen = filterList.PointToScreen(new Point(
                        row.Left + 16, row.Top + row.Height / 2));
                    var drag = new DragEventArgs(data, keyState,
                        screen.X, screen.Y,
                        DragDropEffects.Copy | DragDropEffects.Move,
                        DragDropEffects.None);
                    object?[] arguments = [drag, null, null, null];
                    Assert.True((bool)resolve.Invoke(panel, arguments)!);
                    Assert.Equal(expected, arguments[2]);
                    Assert.Equal(expectedEffect, arguments[3]);
                }

                AssertDestination(FindFilterItem(filterList, "match-folder"),
                    targetFolder, 0, DragDropEffects.Move);
                AssertDestination(FindFilterItem(filterList, "match-file.txt"),
                    viewedFolder, 0, DragDropEffects.Move);
                AssertDestination(FindFilterItem(filterList, "match-folder"),
                    targetFolder, 0x0008, DragDropEffects.Copy);

                Rectangle lastRow = filterList.GetItemRect(
                    filterList.VirtualListSize - 1);
                Assert.True(lastRow.Bottom + 8 < filterList.ClientSize.Height);
                Point blankScreen = filterList.PointToScreen(
                    new Point(16, lastRow.Bottom + 8));
                var blankDrag = new DragEventArgs(data, 0,
                    blankScreen.X, blankScreen.Y,
                    DragDropEffects.Copy | DragDropEffects.Move,
                    DragDropEffects.None);
                object?[] blankArguments = [blankDrag, null, null, null];
                Assert.True((bool)resolve.Invoke(panel, blankArguments)!);
                Assert.Equal(viewedFolder, blankArguments[2]);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FilteredDeleteShortcuts_UseSelectedResultFromListAndSearchBox()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.FilterDelete.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "shortcut-file.txt");
        await File.WriteAllTextAsync(file, "test");

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                var requests = new List<(FileOperationKind Kind, string[] Paths)>();
                using var manager = new OperationManager(() => null,
                    (kind, paths) =>
                    {
                        requests.Add((kind, paths.ToArray()));
                        return false;
                    });
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));

                TextBox filterTextBox = GetField<TextBox>(panel,
                    "_filterTextBox");
                ListView filterList = GetField<ListView>(panel,
                    "_filterListView");
                filterTextBox.Text = "shortcut";
                await WaitUntilAsync(() => filterList.VirtualListSize == 1);
                filterList.Items[0].Selected = true;

                var recycleKey = new KeyEventArgs(Keys.Control | Keys.Delete);
                InvokeFilterKey(panel, "OnFilterTextBoxKeyDown", filterTextBox,
                    recycleKey);
                Assert.True(recycleKey.SuppressKeyPress);

                var permanentKey = new KeyEventArgs(
                    Keys.Control | Keys.Shift | Keys.Delete);
                InvokeFilterKey(panel, "OnFilterListKeyDown", filterList,
                    permanentKey);
                Assert.True(permanentKey.SuppressKeyPress);
                Assert.Equal(2, requests.Count);
                Assert.Equal(FileOperationKind.Delete, requests[0].Kind);
                Assert.Equal([file], requests[0].Paths);
                Assert.Equal(FileOperationKind.DeletePermanently,
                    requests[1].Kind);
                Assert.Equal([file], requests[1].Paths);
                Assert.True(File.Exists(file));
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task FilteredResults_ShowIconsAndF2RenamesFilesAndFolders()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.FilterRename.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string originalFile = Path.Combine(folder, "sample.txt");
        string renamedFile = Path.Combine(folder, "sample-new.txt");
        string originalDirectory = Path.Combine(folder, "sample-folder");
        string renamedDirectory = Path.Combine(folder, "sample-new-folder");
        await File.WriteAllTextAsync(originalFile, "test");
        Directory.CreateDirectory(originalDirectory);

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                TextBox filterTextBox = GetField<TextBox>(panel,
                    "_filterTextBox");
                ListView filterList = GetField<ListView>(panel,
                    "_filterListView");
                filterTextBox.Text = "sample";

                await WaitUntilAsync(() => filterList.VirtualListSize == 2);
                Assert.NotNull(filterList.SmallImageList);
                for (int index = 0; index < filterList.VirtualListSize; index++)
                    Assert.True(filterList.Items[index].ImageIndex >= 0);
                Assert.True(filterList.SmallImageList.Images.Count >= 2);

                int fileIndex = FindFilterItem(filterList, "sample.txt");
                filterList.Items[fileIndex].Selected = true;
                filterList.Items[fileIndex].Focused = true;
                var fileRenameKey = new KeyEventArgs(Keys.F2);
                InvokeFilterKey(panel, "OnFilterListKeyDown", filterList,
                    fileRenameKey);
                Assert.True(fileRenameKey.SuppressKeyPress);
                TextBox editor = GetField<TextBox>(panel,
                    "_filterRenameEditor");
                Assert.Equal("sample.txt", editor.Text);
                editor.Text = "sample-new.txt";
                InvokeFilterKey(panel, "OnFilterRenameEditorKeyDown", editor,
                    new KeyEventArgs(Keys.Enter));
                await WaitUntilAsync(() => File.Exists(renamedFile)
                    && !File.Exists(originalFile)
                    && typeof(PanelView).GetField("_filterRenameEditor",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .GetValue(panel) is null);
                Assert.True(filterList.Visible);
                Assert.Equal("sample", filterTextBox.Text);
                Assert.Equal(2, filterList.VirtualListSize);
                Assert.True(FindFilterItem(filterList, "sample-new.txt") >= 0);

                filterList.SelectedIndices.Clear();
                int directoryIndex = FindFilterItem(filterList,
                    "sample-folder");
                filterList.Items[directoryIndex].Selected = true;
                filterList.Items[directoryIndex].Focused = true;
                var folderRenameKey = new KeyEventArgs(Keys.F2);
                InvokeFilterKey(panel, "OnFilterTextBoxKeyDown", filterTextBox,
                    folderRenameKey);
                Assert.True(folderRenameKey.SuppressKeyPress);
                editor = GetField<TextBox>(panel, "_filterRenameEditor");
                Assert.Equal("sample-folder", editor.Text);
                editor.Text = "sample-new-folder";
                InvokeFilterKey(panel, "OnFilterRenameEditorKeyDown", editor,
                    new KeyEventArgs(Keys.Enter));
                await WaitUntilAsync(() => Directory.Exists(renamedDirectory)
                    && !Directory.Exists(originalDirectory)
                    && typeof(PanelView).GetField("_filterRenameEditor",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .GetValue(panel) is null);
                Assert.True(filterList.Visible);
                Assert.Equal("sample", filterTextBox.Text);
                Assert.Equal(2, filterList.VirtualListSize);
                Assert.True(FindFilterItem(filterList, "sample-new-folder") >= 0);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task OppositePaneCommands_UseAllSelectedFilteredFilesAndFolders()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.OppositePane.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "transfer-file.txt");
        string child = Path.Combine(folder, "transfer-folder");
        await File.WriteAllTextAsync(file, "test");
        Directory.CreateDirectory(child);

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));

                var requests = new List<OppositePaneTransferRequest>();
                panel.TransferToOtherPaneRequested += (_, request) =>
                    requests.Add(request);
                TextBox filterTextBox = GetField<TextBox>(panel,
                    "_filterTextBox");
                ListView filterList = GetField<ListView>(panel,
                    "_filterListView");
                filterTextBox.Text = "transfer";
                await WaitUntilAsync(() => filterList.VirtualListSize == 2);
                filterList.Items[0].Selected = true;
                filterList.Items[1].Selected = true;

                panel.ExecuteCommand(CommandBar.Cmd.CopyToOtherPane);
                panel.ExecuteCommand(CommandBar.Cmd.MoveToOtherPane);

                Assert.Equal([FileOperationKind.Copy, FileOperationKind.Move],
                    requests.Select(static request => request.Kind));
                foreach (OppositePaneTransferRequest request in requests)
                    Assert.Equal([file, child], request.Paths
                        .OrderBy(static path => path,
                            StringComparer.OrdinalIgnoreCase));
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task EscapeWithSelectedFilteredResult_ClearsListSafely()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.FilterEscape.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        for (int index = 0; index < 3; index++)
            await File.WriteAllTextAsync(
                Path.Combine(folder, $"match-{index}.txt"), "test");

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                TextBox filterTextBox = GetField<TextBox>(panel,
                    "_filterTextBox");
                ListView filterList = GetField<ListView>(panel,
                    "_filterListView");

                for (int cycle = 0; cycle < 12; cycle++)
                {
                    filterTextBox.Text = "match";
                    await WaitUntilAsync(() => filterList.VirtualListSize == 3);
                    filterList.Items[2].Selected = true;
                    filterList.Items[2].Focused = true;
                    InvokeFilterKey(panel,
                        cycle % 2 == 0
                            ? "OnFilterListKeyDown"
                            : "OnFilterTextBoxKeyDown",
                        cycle % 2 == 0 ? filterList : filterTextBox,
                        new KeyEventArgs(Keys.Escape));
                    Assert.False(filterList.Visible);
                    Assert.Equal(0, filterList.VirtualListSize);
                    await Task.Delay(20);
                }

                filterTextBox.Text = "match";
                await WaitUntilAsync(() => filterList.VirtualListSize == 3);
                filterList.Items[2].Selected = true;
                filterList.Items[2].Focused = true;
                filterTextBox.Text = "match-0";
                await WaitUntilAsync(() => filterList.VirtualListSize == 1);
                Assert.Equal("match-0.txt", filterList.Items[0].Text);
                InvokeFilterKey(panel, "OnFilterTextBoxKeyDown", filterTextBox,
                    new KeyEventArgs(Keys.Escape));
                Assert.Equal(0, filterList.VirtualListSize);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task FilteredResults_SortByHeadersAndKeepSelectedPath()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.FilterSort.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(folder, "find-folder-a"));
        Directory.CreateDirectory(Path.Combine(folder, "find-folder-z"));
        string fileA = Path.Combine(folder, "find-a.txt");
        string fileB = Path.Combine(folder, "find-b.log");
        string fileC = Path.Combine(folder, "find-c.txt");
        await File.WriteAllBytesAsync(fileA, new byte[20]);
        await File.WriteAllBytesAsync(fileB, new byte[3]);
        await File.WriteAllBytesAsync(fileC, new byte[100]);
        File.SetLastWriteTime(fileA, new DateTime(2022, 1, 1));
        File.SetLastWriteTime(fileB, new DateTime(2020, 1, 1));
        File.SetLastWriteTime(fileC, new DateTime(2021, 1, 1));

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                TextBox filterTextBox = GetField<TextBox>(panel,
                    "_filterTextBox");
                ListView filterList = GetField<ListView>(panel,
                    "_filterListView");
                filterTextBox.Text = "find";
                await WaitUntilAsync(() => filterList.VirtualListSize == 5);

                Assert.Equal(["find-folder-a", "find-folder-z", "find-a.txt",
                    "find-b.log", "find-c.txt"], GetFilterNames(filterList));
                filterList.Items[FindFilterItem(filterList, "find-a.txt")].Selected = true;

                ClickFilterColumn(panel, filterList, "Size");
                Assert.Equal(["find-b.log", "find-a.txt", "find-c.txt"],
                    GetFilterNames(filterList).Skip(2));
                Assert.Equal(fileA, GetSelectedFilterPath(filterList));

                ClickFilterColumn(panel, filterList, "Size");
                Assert.Equal(["find-c.txt", "find-a.txt", "find-b.log"],
                    GetFilterNames(filterList).Skip(2));
                Assert.Equal(fileA, GetSelectedFilterPath(filterList));

                ClickFilterColumn(panel, filterList, "Type");
                Assert.Equal(["find-b.log", "find-c.txt", "find-a.txt"],
                    GetFilterNames(filterList).Skip(2));
                ClickFilterColumn(panel, filterList, "Date modified");
                Assert.Equal(["find-b.log", "find-c.txt", "find-a.txt"],
                    GetFilterNames(filterList).Skip(2));
                ClickFilterColumn(panel, filterList, "Date modified");
                Assert.Equal(["find-a.txt", "find-c.txt", "find-b.log"],
                    GetFilterNames(filterList).Skip(2));

                ClickFilterColumn(panel, filterList, "Name");
                Assert.Equal(["find-a.txt", "find-b.log", "find-c.txt"],
                    GetFilterNames(filterList).Skip(2));
                ClickFilterColumn(panel, filterList, "Name");
                Assert.Equal(["find-folder-z", "find-folder-a", "find-c.txt",
                    "find-b.log", "find-a.txt"], GetFilterNames(filterList));

                ClickFilterColumn(panel, filterList, "Type");
                Assert.Equal(["find-folder-z", "find-folder-a"],
                    GetFilterNames(filterList).Take(2));
                ClickFilterColumn(panel, filterList, "Type");
                Assert.Equal(["find-folder-z", "find-folder-a"],
                    GetFilterNames(filterList).Take(2));
                ClickFilterColumn(panel, filterList, "Name");
                ClickFilterColumn(panel, filterList, "Name");

                filterTextBox.Text = "find-c";
                await WaitUntilAsync(() => filterList.VirtualListSize == 1);
                filterTextBox.Text = "find";
                await WaitUntilAsync(() => filterList.VirtualListSize == 5);
                Assert.Equal(["find-folder-z", "find-folder-a", "find-c.txt",
                    "find-b.log", "find-a.txt"], GetFilterNames(filterList));
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task FilteredResults_ShowAddedDetailsColumnsAndSortByThem()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.FilterColumns.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string older = Path.Combine(folder, "extra-older.txt");
        string newer = Path.Combine(folder, "extra-newer.log");
        await File.WriteAllTextAsync(older, "old");
        await File.WriteAllTextAsync(newer, "new");
        File.SetCreationTime(older, new DateTime(2020, 1, 1));
        File.SetCreationTime(newer, new DateTime(2022, 1, 1));

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));

                TextBox filterTextBox = GetField<TextBox>(panel,
                    "_filterTextBox");
                ListView filterList = GetField<ListView>(panel,
                    "_filterListView");
                var managedList = GetField<ManagedDetailsListView>(panel,
                    "_managedDetailsListView");
                filterTextBox.Text = "extra";
                await WaitUntilAsync(() => filterList.VirtualListSize == 2);
                Assert.Equal(managedList.Columns.Cast<ColumnHeader>()
                        .Select(static column => column.Text),
                    filterList.Columns.Cast<ColumnHeader>()
                        .Select(static column => column.Text));

                typeof(ManagedDetailsListView)
                    .GetMethod("ApplyColumnSelection",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(managedList,
                        [new HashSet<string>(["Name", "DateModified", "Type",
                            "Size", "DateCreated", "Attributes", "Extension",
                            "FullPath"])]);
                await WaitUntilAsync(() => filterList.Columns.Count == 8
                    && filterList.VirtualListSize == 2);

                Assert.Equal(["Name", "Date modified", "Type", "Size",
                    "Date created", "Attributes", "Extension", "Full path"],
                    filterList.Columns.Cast<ColumnHeader>()
                        .Select(static column => column.Text));
                Assert.Equal(managedList.Columns.Cast<ColumnHeader>()
                        .Select(static column => column.Text),
                    filterList.Columns.Cast<ColumnHeader>()
                        .Select(static column => column.Text));
                for (int index = 0; index < filterList.Columns.Count; index++)
                    Assert.Equal(managedList.Columns[index].Width,
                        filterList.Columns[index].Width);
                ListViewItem row = filterList.Items[FindFilterItem(filterList,
                    "extra-older.txt")];
                Assert.Equal(File.GetCreationTime(older).ToString("g"),
                    row.SubItems[FindFilterColumn(filterList, "Date created")].Text);
                Assert.Equal(File.GetAttributes(older).ToString(),
                    row.SubItems[FindFilterColumn(filterList, "Attributes")].Text);
                Assert.Equal(".txt",
                    row.SubItems[FindFilterColumn(filterList, "Extension")].Text);
                Assert.Equal(older,
                    row.SubItems[FindFilterColumn(filterList, "Full path")].Text);

                ClickFilterColumn(panel, filterList, "Date created");
                Assert.Equal(["extra-older.txt", "extra-newer.log"],
                    GetFilterNames(filterList));
                ClickFilterColumn(panel, filterList, "Date created");
                Assert.Equal(["extra-newer.log", "extra-older.txt"],
                    GetFilterNames(filterList));
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task DetailsColumnPicker_DateCreatedAppearsInFilteredResults()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.FilterPicker.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "picker-match.txt");
        await File.WriteAllTextAsync(file, "test");
        File.SetCreationTime(file, new DateTime(2021, 2, 3));

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));

                var managedList = GetField<ManagedDetailsListView>(panel,
                    "_managedDetailsListView");
                await WaitUntilAsync(() => managedList.IsHandleCreated
                    && managedList.Visible);
                managedList.OpenColumnChooser();
                ToolStripDropDown? popup = null;
                await WaitUntilAsync(() => (popup = typeof(ManagedDetailsListView)
                    .GetField("_columnChooserPopup",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic)!
                    .GetValue(managedList) as ToolStripDropDown) is not null);
                CheckedListBox choices = GetField<CheckedListBox>(popup!,
                    "_columnList");
                int dateCreatedIndex = choices.Items
                    .Cast<ManagedDetailsListView.ColumnDefinition>()
                    .Select((column, index) => (column, index))
                    .First(entry => entry.column.Id == "DateCreated").index;
                var shellColumn = choices.Items
                    .Cast<ManagedDetailsListView.ColumnDefinition>()
                    .Select((column, index) => (column, index))
                    .First(entry => entry.column.Text == "Authors"
                        && entry.column.PropertyKey is not null);
                choices.SetItemChecked(dateCreatedIndex, true);
                choices.SetItemChecked(shellColumn.index, true);
                await WaitUntilAsync(() => managedList.Columns
                    .Cast<ColumnHeader>()
                    .Any(static column => column.Text == "Date created")
                    && managedList.Columns.Cast<ColumnHeader>()
                        .Any(column => column.Text == shellColumn.column.Text));
                popup!.Close();

                typeof(ManagedDetailsListView)
                    .GetMethod("ApplyColumnSelection",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(managedList,
                        [new HashSet<string>(["Name", "DateModified", "Type",
                            "Size", "DateCreated", "Attributes", "Extension",
                            "FullPath", shellColumn.column.Id])]);
                await WaitUntilAsync(() => managedList.Columns.Count == 9);
                NativeMethods.SendMessageI(managedList.Handle,
                    NativeMethods.LVM_SCROLL, new IntPtr(250), IntPtr.Zero);
                int managedOrigin = GetHorizontalOrigin(managedList);
                Assert.True(managedOrigin > 0);

                TextBox filterTextBox = GetField<TextBox>(panel,
                    "_filterTextBox");
                ListView filterList = GetField<ListView>(panel,
                    "_filterListView");
                filterTextBox.Text = "picker-match";
                await WaitUntilAsync(() => filterList.VirtualListSize == 1);
                Assert.True(GetHorizontalOrigin(filterList) > 0);
                Assert.Equal(managedList.Columns.Cast<ColumnHeader>()
                        .Select(static column => column.Text),
                    filterList.Columns.Cast<ColumnHeader>()
                        .Select(static column => column.Text));
                Assert.Equal(filterList.Columns.Count,
                    filterList.Items[0].SubItems.Count);
                FindFilterColumn(filterList, shellColumn.column.Text);
                int columnIndex = FindFilterColumn(filterList, "Date created");
                Assert.Equal(File.GetCreationTime(file).ToString("g"),
                    filterList.Items[0].SubItems[columnIndex].Text);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task NativeDetailsColumns_AppearInFilteredResultsInTheSameOrder()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.NativeFilterColumns.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "native-match.txt");
        await File.WriteAllTextAsync(file, "test");

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));

                ExplorerHost host = GetField<List<ExplorerHost>>(panel,
                    "_hosts")[0];
                IReadOnlyList<ExplorerShellColumn> nativeColumns = [];
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    nativeColumns = await host.GetVisibleShellColumnsAsync();
                    if (nativeColumns.Count > 0) break;
                    await Task.Delay(50);
                }
                Assert.NotEmpty(nativeColumns);

                Assert.True(NativeMethods.PSGetPropertyKeyFromName(
                    "System.Author", out NativeMethods.PROPERTYKEY authorKey) >= 0);
                Assert.True(NativeMethods.PSGetPropertyKeyFromName(
                    "System.DateCreated",
                    out NativeMethods.PROPERTYKEY dateCreatedKey) >= 0);
                NativeMethods.PROPERTYKEY[] originalKeys = nativeColumns
                    .Select(static column => column.Key).ToArray();
                NativeMethods.PROPERTYKEY[] withAuthors = originalKeys
                    .Where(key => key.fmtid != authorKey.fmtid
                        || key.pid != authorKey.pid)
                    .Where(key => key.fmtid != dateCreatedKey.fmtid
                        || key.pid != dateCreatedKey.pid)
                    .Append(dateCreatedKey)
                    .Append(authorKey).ToArray();
                await SetNativeColumnsAsync(host, withAuthors);

                try
                {
                    for (int attempt = 0; attempt < 20; attempt++)
                    {
                        nativeColumns = await host.GetVisibleShellColumnsAsync();
                        if (nativeColumns.Any(static column =>
                                column.DisplayName == "Authors")) break;
                        await Task.Delay(50);
                    }
                    Assert.Equal(["Date created", "Authors"],
                        nativeColumns.TakeLast(2)
                            .Select(static column => column.DisplayName));

                    typeof(PanelView)
                        .GetField("_managedDetailsOverlaySuppressed",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic)!
                        .SetValue(panel, true);
                    GetField<ManagedDetailsListView>(panel,
                        "_managedDetailsListView").Visible = false;

                    TextBox filterTextBox = GetField<TextBox>(panel,
                        "_filterTextBox");
                    ListView filterList = GetField<ListView>(panel,
                        "_filterListView");
                    filterTextBox.Text = "native-match";
                    await WaitUntilAsync(() => filterList.VirtualListSize == 1);
                    Assert.Equal(nativeColumns.Select(static column =>
                            column.DisplayName),
                        filterList.Columns.Cast<ColumnHeader>()
                            .Select(static column => column.Text));
                    Assert.Equal(filterList.Columns.Count,
                        filterList.Items[0].SubItems.Count);
                    Assert.Equal(File.GetCreationTime(file).ToString("g"),
                        filterList.Items[0].SubItems[
                            FindFilterColumn(filterList, "Date created")].Text);
                }
                finally
                {
                    await SetNativeColumnsAsync(host, originalKeys);
                }
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string[] GetFilterNames(ListView list) =>
        Enumerable.Range(0, list.VirtualListSize)
            .Select(index => list.Items[index].Text)
            .ToArray();

    private static int GetHorizontalOrigin(ListView list) =>
        NativeMethods.GetScrollPos(list.Handle, NativeMethods.SB_HORZ);

    private static async Task SetNativeColumnsAsync(ExplorerHost host,
        NativeMethods.PROPERTYKEY[] keys)
    {
        BrowserThread thread = GetField<BrowserThread>(host, "_browserThread");
        await thread.InvokeAsync(() =>
        {
            NativeMethods.IExplorerBrowser browser =
                GetField<NativeMethods.IExplorerBrowser>(host, "_browser");
            Guid managerId = typeof(NativeMethods.IColumnManager).GUID;
            int result = browser.GetCurrentView(ref managerId, out IntPtr pointer);
            Assert.True(result >= 0 && pointer != IntPtr.Zero);
            try
            {
                var manager = (NativeMethods.IColumnManager)
                    System.Runtime.InteropServices.Marshal.GetObjectForIUnknown(
                        pointer);
                Assert.True(manager.SetColumns(keys, (uint)keys.Length) >= 0);
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.Release(pointer);
            }
        });
    }

    private static string? GetSelectedFilterPath(ListView list)
    {
        int index = Assert.Single(list.SelectedIndices.Cast<int>());
        return list.Items[index].Tag as string;
    }

    private static int FindFilterColumn(ListView list, string title) =>
        list.Columns.Cast<ColumnHeader>()
            .Select((header, index) => (header, index))
            .First(entry => entry.header.Text == title).index;

    private static void ClickFilterColumn(
        PanelView panel, ListView list, string title) =>
        typeof(PanelView)
            .GetMethod("OnFilterListColumnClick",
                System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(panel, [list,
                new ColumnClickEventArgs(FindFilterColumn(list, title))]);

    private static int FindFilterItem(ListView list, string name)
    {
        int index = FindFilterItemOrNegative(list, name);
        Assert.True(index >= 0, $"Filtered item '{name}' was not found.");
        return index;
    }

    private static int FindFilterItemOrNegative(ListView list, string name)
    {
        for (int index = 0; index < list.VirtualListSize; index++)
        {
            if (string.Equals(list.Items[index].Text, name,
                    StringComparison.Ordinal))
                return index;
        }
        return -1;
    }

    private static void InvokeFilterKey(
        PanelView panel, string methodName, Control sender, KeyEventArgs e) =>
        typeof(PanelView)
            .GetMethod(methodName, System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(panel, [sender, e]);

    [Fact]
    public async Task SelectionCommands_WorkInManagedFilteredAndShellViews()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.Selection.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string[] files = Enumerable.Range(0, 3)
            .Select(index => Path.Combine(folder, $"item-{index}.txt"))
            .ToArray();
        foreach (string file in files)
            await File.WriteAllTextAsync(file, "test");

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));

                var managed = GetField<ManagedDetailsListView>(panel,
                    "_managedDetailsListView");
                await WaitUntilAsync(() => managed.Visible && managed.Items.Count == 3);
                panel.ExecuteCommand(CommandBar.Cmd.SelectAll);
                Assert.Equal(3, managed.SelectedIndices.Count);
                managed.Items[0].Selected = false;
                panel.ExecuteCommand(CommandBar.Cmd.InvertSelection);
                Assert.Equal([0], managed.SelectedIndices.Cast<int>());
                panel.ExecuteCommand(CommandBar.Cmd.SelectNone);
                Assert.Empty(managed.SelectedIndices.Cast<int>());

                TextBox filterText = GetField<TextBox>(panel, "_filterTextBox");
                ListView filtered = GetField<ListView>(panel, "_filterListView");
                filterText.Text = "item-";
                await WaitUntilAsync(() => filtered.Visible
                    && filtered.VirtualListSize == 3);
                panel.ExecuteCommand(CommandBar.Cmd.SelectAll);
                Assert.Equal(3, filtered.SelectedIndices.Count);
                filtered.Items[0].Selected = false;
                panel.ExecuteCommand(CommandBar.Cmd.InvertSelection);
                Assert.Equal([0], filtered.SelectedIndices.Cast<int>());
                panel.ExecuteCommand(CommandBar.Cmd.SelectNone);
                Assert.Empty(filtered.SelectedIndices.Cast<int>());

                filterText.Text = "";
                await WaitUntilAsync(() => !filtered.Visible);
                panel.ExecuteCommand(CommandBar.Cmd.ViewList);
                await WaitUntilAsync(() => !managed.Visible);
                ExplorerHost host = GetField<List<ExplorerHost>>(panel, "_hosts").Single();
                host.SelectItemPath(files[0]);
                await WaitUntilAsync(() => host.GetSelectedFileSystemPathsSnapshot()
                    .Contains(files[0], StringComparer.OrdinalIgnoreCase));

                panel.ExecuteCommand(CommandBar.Cmd.InvertSelection);
                await WaitUntilAsync(() => host.GetSelectedFileSystemPathsSnapshot()
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .SequenceEqual(files.Skip(1)));
                panel.ExecuteCommand(CommandBar.Cmd.SelectNone);
                await WaitUntilAsync(() => host.GetSelectedFileSystemPathsSnapshot().Count == 0);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewIcon_ClosesPaneAndKeepsItClosedAfterSelectionAndRefresh()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.PreviewToggle.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string first = Path.Combine(folder, "first.txt");
        string second = Path.Combine(folder, "second.txt");
        await File.WriteAllTextAsync(first, "First preview");
        await File.WriteAllTextAsync(second, "Second preview");
        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                var list = GetField<ManagedDetailsListView>(panel, "_managedDetailsListView");
                var band = GetField<ExplorerCommandBand>(panel, "_explorerCommandBand");
                var region = GetField<Panel>(panel, "_previewRegion");
                var preview = GetField<PreviewPane>(panel, "_previewPanel");
                var text = GetField<RichTextBox>(preview, "_textPreview");
                var fileHost = GetField<Panel>(panel, "_hostContainer");
                var commandBar = GetField<CommandBar>(panel, "_commandBar");
                var menuItem = GetField<ToolStripMenuItem>(commandBar, "_miPreviewPane");
                ToolStripButton icon = band.Items.OfType<ToolStripButton>()
                    .Single(item => item.ToolTipText == "Toggle preview pane");
                await WaitUntilAsync(() => list.Visible && list.Items.Count == 2 && band.Visible);
                int originalFileViewWidth = fileHost.Width;
                list.Items.Cast<ListViewItem>().Single(item => item.Tag as string == first)
                    .Selected = true;
                icon.PerformClick();
                await WaitUntilAsync(() => text.Visible && text.Text == "First preview");
                Assert.True(region.Visible);
                Assert.True(icon.Checked);
                Assert.True(menuItem.Checked);
                Assert.True(fileHost.Width < originalFileViewWidth);

                icon.PerformClick();
                Assert.False(region.Visible);
                Assert.False(text.Visible);
                Assert.False(icon.Checked);
                Assert.False(menuItem.Checked);
                Assert.Equal(originalFileViewWidth, fileHost.Width);

                list.SelectedItems.Clear();
                list.Items.Cast<ListViewItem>().Single(item => item.Tag as string == second)
                    .Selected = true;
                panel.PollPath();
                int refreshes = 0;
                list.DirectoryLoadCompleted += (_, _) => refreshes++;
                panel.RefreshCurrentFolder();
                await WaitUntilAsync(() => refreshes > 0);
                Assert.False(region.Visible);
                Assert.False(text.Visible);
                Assert.False(icon.Checked);
                Assert.Equal(originalFileViewWidth, fileHost.Width);

                icon.PerformClick();
                await WaitUntilAsync(() => text.Visible && text.Text == "Second preview");
                Assert.True(icon.Checked);
                menuItem.PerformClick();
                Assert.False(region.Visible);
                Assert.False(icon.Checked);
                Assert.False(menuItem.Checked);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task DetailsRename_RequiresSelectionAndIgnoresDeselectedFocusedItem(
        bool isDirectory, bool largeDirectory, bool useKeyboard)
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.RenameSelection.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            int itemCount = largeDirectory ? ManagedDetailsListView.VirtualizationThreshold : 2;
            for (int index = 0; index < itemCount; index++)
            {
                string path = Path.Combine(folder, $"item-{index:D4}");
                if (isDirectory)
                    Directory.CreateDirectory(path);
                else
                    await File.WriteAllTextAsync(path + ".txt", string.Empty);
            }

            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                var list = GetField<ManagedDetailsListView>(panel, "_managedDetailsListView");
                await WaitUntilAsync(() => list.Visible && list.HasCompletedLoad(folder));
                list.ApplyShellDisplaySettings(false, false, true, true);
                await WaitUntilAsync(() => list.HasCompletedLoad(folder));
                Assert.Equal(largeDirectory, list.VirtualMode);

                void Rename()
                {
                    if (!useKeyboard)
                    {
                        panel.ExecuteCommand(CommandBar.Cmd.Rename);
                        return;
                    }

                    var key = new KeyEventArgs(Keys.F2);
                    typeof(ManagedDetailsListView).GetMethod("OnKeyDown",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.DeclaredOnly)!
                        .Invoke(list, [list, key]);
                    Assert.True(key.SuppressKeyPress);
                }

                list.Items[0].Selected = true;
                list.Items[0].Focused = true;
                panel.ExecuteCommand(CommandBar.Cmd.SelectNone);
                Assert.Empty(list.SelectedPaths);
                Assert.Equal(0, list.FocusedItem?.Index);

                Rename();

                Assert.Equal(IntPtr.Zero, NativeMethods.SendMessageI(list.Handle,
                    NativeMethods.LVM_GETEDITCONTROL, IntPtr.Zero, IntPtr.Zero));
                Assert.Empty(list.SelectedPaths);
                Assert.Equal(largeDirectory, list.VirtualMode);

                // A different selected row must win over the old focus marker.
                list.Items[1].Selected = true;
                list.Items[0].Focused = true;
                string selectedPath = Assert.IsType<string>(list.SelectedPath);
                Rename();

                Assert.NotEqual(IntPtr.Zero, NativeMethods.SendMessageI(list.Handle,
                    NativeMethods.LVM_GETEDITCONTROL, IntPtr.Zero, IntPtr.Zero));
                Assert.Equal([selectedPath], list.SelectedPaths);
                Assert.Equal(selectedPath, list.FocusedItem?.Tag);
                NativeMethods.SendMessageI(list.Handle, 0x10B3 /* LVM_CANCELEDITLABEL */,
                    IntPtr.Zero, IntPtr.Zero);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task DetailsRename_PreservesSelectedAndFocusedPathAfterRefresh(
        bool isDirectory, bool largeDirectory, bool moveToBeginning)
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.DetailsRename.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string originalName = moveToBeginning ? "z-original" : "a-original";
        string renamedName = moveToBeginning ? "a-renamed" : "z-renamed";
        string original = Path.Combine(folder, isDirectory ? originalName : originalName + ".txt");
        string renamed = Path.Combine(folder, isDirectory ? renamedName : renamedName + ".txt");
        string middle = Path.Combine(folder, isDirectory ? "middle" : "middle.txt");
        if (isDirectory)
        {
            Directory.CreateDirectory(original);
            Directory.CreateDirectory(middle);
        }
        else
        {
            await File.WriteAllTextAsync(original, "rename me");
            await File.WriteAllTextAsync(middle, "keep me");
        }
        int fillerCount = largeDirectory ? ManagedDetailsListView.VirtualizationThreshold : 80;
        for (int index = 0; index < fillerCount; index++)
        {
            if (isDirectory)
                Directory.CreateDirectory(Path.Combine(folder, $"filler-{index:D4}"));
            else
                await File.WriteAllTextAsync(Path.Combine(folder, $"filler-{index:D4}.txt"), "");
        }

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                using var focusTarget = new TextBox { Dock = DockStyle.Bottom };
                form.Controls.Add(panel);
                form.Controls.Add(focusTarget);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                var list = GetField<ManagedDetailsListView>(panel, "_managedDetailsListView");
                await WaitUntilAsync(() => list.Visible && list.Items.Count == fillerCount + 2);
                list.ApplyShellDisplaySettings(false, false, true, true);
                list.SetSortState("Name", ascending: true);
                await WaitUntilAsync(() => list.HasCompletedLoad(folder));
                Assert.Equal(largeDirectory, list.VirtualMode);
                int originalIndex = Enumerable.Range(0, list.Items.Count)
                    .Single(index => string.Equals(list.Items[index].Tag as string,
                        original, StringComparison.OrdinalIgnoreCase));
                list.Items[originalIndex].Selected = true;
                list.Items[originalIndex].Focused = true;
                list.BeginRename();
                CompleteDetailsRename(list, Path.GetFileName(renamed));

                // Completion and watcher notifications can queue independent
                // reloads while the label editor is being torn down.
                panel.BeginInvoke((MethodInvoker)panel.RefreshCurrentFolder);
                focusTarget.Focus();
                await WaitUntilAsync(() => list.SelectedPath == renamed
                    && list.FocusedItem?.Tag as string == renamed);
                Assert.False(File.Exists(original) || Directory.Exists(original));
                Assert.True(isDirectory ? Directory.Exists(renamed) : File.Exists(renamed));
                Assert.Equal(largeDirectory, list.VirtualMode);
                AssertDetailsRowFullyVisible(list, list.FocusedItem!.Index, "after rename");
                Assert.Same(focusTarget, form.ActiveControl);

                int completedLoads = 0;
                list.DirectoryLoadCompleted += (_, _) => completedLoads++;
                panel.RefreshCurrentFolder();
                await WaitUntilAsync(() => completedLoads > 0);
                Assert.Equal(renamed, list.SelectedPath);
                Assert.Equal(renamed, list.FocusedItem?.Tag);
                // An isolated rename preserves the row's position. Only the
                // completed explicit refresh applies its new sorted position.
                Assert.True(Math.Abs(originalIndex - list.FocusedItem!.Index) > fillerCount / 2,
                    "Explicit refresh must apply the renamed row's sorted position.");
                AssertDetailsRowFullyVisible(list, list.FocusedItem!.Index, "after explicit refresh");

                // A later watcher refresh must preserve the new path too.
                int beforeWatch = completedLoads;
                await File.WriteAllTextAsync(Path.Combine(folder, "watcher.txt"), "changed");
                await WaitUntilAsync(() => completedLoads > beforeWatch
                    && list.Items.Count == fillerCount + 3);
                Assert.Equal(renamed, list.SelectedPath);
                Assert.Equal(renamed, list.FocusedItem?.Tag);
                AssertDetailsRowFullyVisible(list, list.FocusedItem!.Index, "after watcher refresh");
                Assert.Same(focusTarget, form.ActiveControl);

                // A refresh must respect scrolling after the rename, even when
                // the selected row has deliberately been scrolled out of view.
                int scrollTargetIndex = moveToBeginning ? list.Items.Count / 2 : 0;
                list.TopItem = list.Items[scrollTargetIndex];
                string? scrolledTopPath = list.TopItem?.Tag as string;
                Assert.Equal(list.Items[scrollTargetIndex].Tag, scrolledTopPath);
                Assert.False(IsDetailsRowFullyVisible(list, list.FocusedItem!.Index));
                int beforeScrolledRefresh = completedLoads;
                panel.RefreshCurrentFolder();
                await WaitUntilAsync(() => completedLoads > beforeScrolledRefresh);
                Assert.Equal(renamed, list.SelectedPath);
                Assert.Equal(renamed, list.FocusedItem?.Tag);
                Assert.Equal(scrolledTopPath, list.TopItem?.Tag);
                Assert.False(IsDetailsRowFullyVisible(list, list.FocusedItem!.Index));
                Assert.Same(focusTarget, form.ActiveControl);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void AssertDetailsRowFullyVisible(ListView list, int index, string stage)
    {
        Rectangle rowBounds = list.GetItemRect(index);
        Rectangle viewport = GetDetailsRowsViewport(list);
        Assert.True(rowBounds.Top >= viewport.Top && rowBounds.Bottom <= viewport.Bottom,
            $"Row {index} is outside the viewport {stage}: "
            + $"row top/bottom={rowBounds.Top}/{rowBounds.Bottom}, "
            + $"viewport top/bottom={viewport.Top}/{viewport.Bottom}.");
    }

    private static bool IsDetailsRowFullyVisible(ListView list, int index)
    {
        Rectangle rowBounds = list.GetItemRect(index);
        Rectangle viewport = GetDetailsRowsViewport(list);
        return rowBounds.Top >= viewport.Top && rowBounds.Bottom <= viewport.Bottom;
    }

    private static Rectangle GetDetailsRowsViewport(ListView list)
    {
        Rectangle viewport = list.ClientRectangle;
        IntPtr header = NativeMethods.SendMessageI(list.Handle,
            NativeMethods.LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, header);
        Assert.True(NativeMethods.GetWindowRect(header, out NativeMethods.RECT headerBounds));
        int rowsTop = list.PointToClient(new Point(headerBounds.Left, headerBounds.Bottom)).Y;
        return Rectangle.FromLTRB(viewport.Left, Math.Max(viewport.Top, rowsTop),
            viewport.Right, viewport.Bottom);
    }

    [Fact]
    public async Task DetailsRename_WhenDestinationExists_KeepsOriginalSelectionAndFocus()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.FailedDetailsRename.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string original = Path.Combine(folder, "original.txt");
        string existing = Path.Combine(folder, "existing.txt");
        await File.WriteAllTextAsync(original, "original");
        await File.WriteAllTextAsync(existing, "existing");
        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([folder]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                var list = GetField<ManagedDetailsListView>(panel, "_managedDetailsListView");
                await WaitUntilAsync(() => list.Visible && list.Items.Count == 2);
                int originalIndex = Enumerable.Range(0, list.Items.Count)
                    .Single(index => list.Items[index].Tag as string == original);
                list.Items[originalIndex].Selected = true;
                list.Items[originalIndex].Focused = true;
                list.BeginRename();
                CompleteDetailsRename(list, Path.GetFileName(existing));
                var queuedCompletion = new TaskCompletionSource();
                panel.BeginInvoke((MethodInvoker)(() => queuedCompletion.TrySetResult()));
                await queuedCompletion.Task;
                Assert.Equal(original, list.SelectedPath);
                Assert.Equal(original, list.FocusedItem?.Tag);
                Assert.Equal("original", await File.ReadAllTextAsync(original));
                Assert.Equal("existing", await File.ReadAllTextAsync(existing));
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void CompleteDetailsRename(ManagedDetailsListView list, string newName)
    {
        IntPtr editor = NativeMethods.SendMessageI(list.Handle,
            NativeMethods.LVM_GETEDITCONTROL, IntPtr.Zero, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, editor);
        IntPtr text = System.Runtime.InteropServices.Marshal.StringToHGlobalUni(newName);
        try
        {
            NativeMethods.SendMessageI(editor, 0x000C /* WM_SETTEXT */, IntPtr.Zero, text);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(text);
        }
        NativeMethods.SendMessageI(list.Handle, 0x1016 /* LVM_ENDEDITLABELNOW */,
            IntPtr.Zero, IntPtr.Zero);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!condition())
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Delay(40, timeout.Token);
        }
    }

    private static async Task RunOnStaFormAsync(Func<Form, Task> action)
    {
        var completed = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var threadExited = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form
                {
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-30000, -30000),
                    Size = new Size(900, 600),
                };
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        await action(form);
                        completed.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        completed.TrySetException(ex);
                    }
                    finally
                    {
                        form.Close();
                    }
                };
                Application.Run(form);
            }
            catch (Exception ex)
            {
                completed.TrySetException(ex);
            }
            finally
            {
                threadExited.TrySetResult();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await threadExited.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static T GetField<T>(object instance, string name) where T : class =>
        (T)(instance.GetType()
            .GetField(name, System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(instance)
            ?? throw new InvalidOperationException($"Field '{name}' was null."));
}

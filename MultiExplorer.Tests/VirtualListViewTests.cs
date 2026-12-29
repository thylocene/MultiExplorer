using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class VirtualListViewTests
{
    [Fact]
    public void InvalidatingRowsPreservesOtherCachedItemsAndEvictionOrder()
    {
        var cache = new VirtualListItemCache(3);
        ListViewItem first = cache.GetOrCreate(0, static () => new("first"));
        ListViewItem second = cache.GetOrCreate(1, static () => new("second"));
        ListViewItem third = cache.GetOrCreate(2, static () => new("third"));
        cache.RemoveRange(1, 1);
        Assert.Same(first, cache.GetOrCreate(0, static () => throw new InvalidOperationException()));
        Assert.Same(third, cache.GetOrCreate(2, static () => throw new InvalidOperationException()));
        Assert.NotSame(second, cache.GetOrCreate(1, static () => new("updated")));
        cache.GetOrCreate(3, static () => new("fourth"));
        Assert.Equal(3, cache.Count);
        Assert.NotSame(first, cache.GetOrCreate(0, static () => new("first again")));
    }

    [Theory]
    [InlineData(511, false, false, false)]
    [InlineData(512, false, false, true)]
    [InlineData(10_000, true, false, true)]
    [InlineData(10_000, false, true, true)]
    public void ShouldVirtualizeRows_UsesTheLargeUngroupedPath(
        int itemCount,
        bool grouping,
        bool checkBoxes,
        bool expected)
    {
        Assert.Equal(expected, ManagedDetailsListView.ShouldVirtualizeRows(
            itemCount, grouping, checkBoxes));
    }

    [Fact]
    public void VirtualListItemCache_BoundsItsManagedWorkingSet()
    {
        var cache = new VirtualListItemCache(capacity: 2);
        ListViewItem first = cache.GetOrCreate(0, static () => new ListViewItem("first"));

        cache.GetOrCreate(1, static () => new ListViewItem("second"));
        cache.GetOrCreate(2, static () => new ListViewItem("third"));
        ListViewItem recreated = cache.GetOrCreate(
            0, static () => new ListViewItem("first-again"));

        Assert.Equal(2, cache.Count);
        Assert.NotSame(first, recreated);
        Assert.Equal("first-again", recreated.Text);
    }

    [Fact]
    public async Task InlineRename_DoesNotPaintTheOldNameBehindTheEditor()
    {
        await RunInStaAsync(() =>
        {
            using var list = new ManagedDetailsListView();
            ListViewItem item = list.Items.Add("New folder");
            var draw = typeof(ManagedDetailsListView).GetMethod("OnDrawSubItem",
                BindingFlags.Instance | BindingFlags.NonPublic
                | BindingFlags.DeclaredOnly)!;
            var editingIndex = typeof(ManagedDetailsListView).GetField(
                "_editingItemIndex", BindingFlags.Instance | BindingFlags.NonPublic)!;

            int DrawAndCountTextPixels()
            {
                using var bitmap = new Bitmap(220, 32);
                using Graphics graphics = Graphics.FromImage(bitmap);
                graphics.Clear(ThemeManager.Window);
                var args = new DrawListViewSubItemEventArgs(graphics,
                    new Rectangle(0, 0, 220, 32), item, item.SubItems[0],
                    0, 0, list.Columns[0], ListViewItemStates.Default);
                draw.Invoke(list, [list, args]);
                int differentPixels = 0;
                for (int y = 0; y < bitmap.Height; y++)
                for (int x = 0; x < bitmap.Width; x++)
                    if (bitmap.GetPixel(x, y).ToArgb()
                        != ThemeManager.Window.ToArgb())
                        differentPixels++;
                return differentPixels;
            }

            Assert.True(DrawAndCountTextPixels() > 0);
            editingIndex.SetValue(list, item.Index);
            Assert.Equal(0, DrawAndCountTextPixels());
        });
    }

    [Fact]
    public async Task CreatedTextDocument_RenameEditorKeepsSpaceFromQuickLook()
    {
        string folder = Path.Combine(Path.GetTempPath(),
            $"MultiExplorer-document-rename-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var document = new ShellNewMenu.ShellNewItem("Text Document",
                ShellNewMenu.ShellNewKind.EmptyFile, ".txt", null, null, null);
            Assert.True(ShellNewMenu.TryExecute(document, folder,
                out string? createdPath));
            Assert.NotNull(createdPath);

            await RunInStaAsync(() =>
            {
                using var form = new Form
                {
                    ShowInTaskbar = false,
                    ClientSize = new Size(700, 400),
                };
                using var list = new ManagedDetailsListView
                {
                    Dock = DockStyle.Fill,
                };
                using var timer = new System.Windows.Forms.Timer { Interval = 50 };
                form.Controls.Add(list);
                DateTime deadline = DateTime.UtcNow.AddSeconds(8);
                bool editorOpened = false;
                string? selectedPathWhileEditing = null;
                int quickLookRequests = 0;
                list.QuickLookRequested += (_, _) => quickLookRequests++;
                form.Shown += (_, _) =>
                {
                    list.ShowDirectory(folder, showHiddenItems: true);
                    list.BeginRenameCreatedItem(createdPath);
                };
                timer.Tick += (_, _) =>
                {
                    IntPtr editor = NativeMethods.SendMessageI(list.Handle,
                        NativeMethods.LVM_GETEDITCONTROL,
                        IntPtr.Zero, IntPtr.Zero);
                    if (editor != IntPtr.Zero)
                    {
                        editorOpened = true;
                        selectedPathWhileEditing = list.SelectedPath;
                        var space = new KeyEventArgs(Keys.Space);
                        typeof(ManagedDetailsListView).GetMethod("OnKeyDown",
                            BindingFlags.Instance | BindingFlags.NonPublic
                            | BindingFlags.DeclaredOnly)!
                            .Invoke(list, [list, space]);
                        form.Close();
                    }
                    else if (DateTime.UtcNow >= deadline)
                    {
                        form.Close();
                    }
                };
                timer.Start();
                Application.Run(form);
                Assert.True(editorOpened,
                    "The created text document never entered inline rename.");
                Assert.Equal(createdPath, selectedPathWhileEditing);
                Assert.Equal(0, quickLookRequests);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task LargeDirectory_UsesVirtualRowsAndPreservesPathSelection()
    {
        const int fileCount = ManagedDetailsListView.VirtualizationThreshold + 8;
        string root = Path.Combine(
            Path.GetTempPath(), $"MultiExplorer-virtual-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            await Task.WhenAll(Enumerable.Range(0, fileCount).Select(index =>
                File.WriteAllTextAsync(
                    Path.Combine(root, $"file-{index:D4}.txt"), string.Empty)));

            var completed = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() => RunVirtualListTest(root, fileCount, completed))
            {
                IsBackground = true,
                Name = "MultiExplorer.VirtualListViewTest",
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(root);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PanelFilterList_UsesNativeVirtualMode()
    {
        await RunInStaAsync(() =>
        {
            using var panel = new PanelView();
            var field = typeof(PanelView).GetField(
                "_filterListView",
                BindingFlags.Instance | BindingFlags.NonPublic);

            var list = Assert.IsAssignableFrom<ListView>(field?.GetValue(panel));
            Assert.True(list.VirtualMode);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PanelRefreshTimer_SupportsVirtualRows(bool selectFile)
    {
        await RunInStaAsync(() =>
        {
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            using var form = new Form
            {
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-25000, -25000),
                ClientSize = new Size(1000, 500),
                AutoScaleDimensions = new SizeF(96, 96),
                AutoScaleMode = AutoScaleMode.Dpi,
            };
            using var panel = new PanelView { Dock = DockStyle.Fill };
            form.Controls.Add(panel);
            form.Show();
            var list = (ManagedDetailsListView)typeof(PanelView)
                .GetField("_managedDetailsListView", instance)!.GetValue(panel)!;
            list.Visible = true;
            string root = Path.Combine(Path.GetTempPath(), "MultiExplorer-virtual-refresh");
            DateTime stamp = DateTime.UtcNow;
            DirectorySnapshotItem[] rows = Enumerable.Range(0, 600)
                .Select(index => new DirectorySnapshotItem($"file-{index:D4}.txt",
                    Path.Combine(root, $"file-{index:D4}.txt"), stamp, stamp,
                    FileAttributes.Normal, 1)).ToArray();
            var snapshot = new DirectorySnapshot(root, stamp, rows);
            object entries = typeof(ManagedDetailsListView).GetMethod("BuildEntries",
                BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null,
                    [snapshot, true, true, list.VisibleColumnDefinitions, CancellationToken.None])!;
            typeof(ManagedDetailsListView).GetField("_entries", instance)!.SetValue(list, entries);
            var selection = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (selectFile) selection.Add(rows[0].FullPath);
            typeof(ManagedDetailsListView).GetMethod("PopulateItems", instance)!.Invoke(list, [selection]);
            Assert.True(list.VirtualMode);
            Assert.Equal(selectFile ? rows[0].FullPath : null, list.SelectedPath);

            var timer = (System.Windows.Forms.Timer)typeof(PanelView)
                .GetField("_managedDetailsRefreshTimer", instance)!.GetValue(panel)!;
            timer.Start();
            typeof(System.Windows.Forms.Timer).GetMethod("OnTick", instance)!
                .Invoke(timer, [EventArgs.Empty]);

            Assert.False(timer.Enabled);
            Assert.Equal(selectFile ? rows[0].FullPath : null, list.SelectedPath);
        });
    }

    [Fact]
    public void RenameRetry_IsAbandonedWhenTheListNavigatesToAnotherFolder()
    {
        const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
        string root = Directory.CreateTempSubdirectory("MultiExplorer.RenameRetry.").FullName;
        try
        {
            string first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
            string pending = Path.Combine(first, "New folder");
            string? remaining = "not read";
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var form = new Form { ShowInTaskbar = false, ClientSize = new Size(800, 500) };
                    using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
                    form.Controls.Add(list);
                    using var finish = new System.Windows.Forms.Timer { Interval = 1200 };
                    form.Shown += (_, _) =>
                    {
                        list.ShowDirectory(first, showHiddenItems: true);
                        typeof(ManagedDetailsListView).GetField("_pendingRenamePath", Instance)!
                            .SetValue(list, pending);
                        typeof(ManagedDetailsListView).GetMethod("StartRenameRetry", Instance)!
                            .Invoke(list, [pending]);
                        // The user opens another folder while the retry waits.
                        list.ShowDirectory(second, showHiddenItems: true);
                        finish.Start();
                    };
                    finish.Tick += (_, _) =>
                    {
                        finish.Stop();
                        remaining = (string?)typeof(ManagedDetailsListView)
                            .GetField("_pendingRenamePath", Instance)!.GetValue(list);
                        form.Close();
                    };
                    Application.Run(form);
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The rename-retry test did not finish.");
            if (failure is not null) throw failure;
            // A retry left running would still be holding its pending rename,
            // and would invalidate and reload the folder the user just opened.
            Assert.Null(remaining);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void RunVirtualListTest(
        string root,
        int fileCount,
        TaskCompletionSource<bool> completed)
    {
        using var form = new Form
        {
            ShowInTaskbar = false,
            ClientSize = new Size(800, 500),
        };
        using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
        using var timer = new System.Windows.Forms.Timer { Interval = 50 };
        form.Controls.Add(list);

        DateTime timeoutUtc = DateTime.UtcNow.AddSeconds(10);
        DateTime? renameEditorSeenUtc = null;
        bool renameRequested = false;
        form.Shown += (_, _) => list.ShowDirectory(root, showHiddenItems: true);
        timer.Tick += (_, _) =>
        {
            try
            {
                if (DateTime.UtcNow >= timeoutUtc)
                    throw new TimeoutException("The virtual directory rows were not populated.");
                if (renameRequested)
                {
                    const uint LvmGetEditControl = 0x1018;
                    IntPtr editor = NativeMethods.SendMessageI(
                        list.Handle, LvmGetEditControl, IntPtr.Zero, IntPtr.Zero);
                    if (editor == IntPtr.Zero)
                    {
                        if (renameEditorSeenUtc is not null)
                        {
                            throw new InvalidOperationException(
                                "A duplicate rename attempt closed the label editor.");
                        }

                        return;
                    }

                    renameEditorSeenUtc ??= DateTime.UtcNow;
                    if (DateTime.UtcNow - renameEditorSeenUtc < TimeSpan.FromMilliseconds(500))
                        return;

                    completed.TrySetResult(true);
                    form.Close();
                    return;
                }

                if (!list.VirtualMode || list.VirtualListSize != fileCount)
                    return;

                int lastIndex = fileCount - 1;
                ListViewItem item = list.Items[lastIndex];
                item.Selected = true;
                item.Focused = true;

                string expectedPath = Path.Combine(
                    root, $"file-{lastIndex:D4}.txt");
                Assert.Equal(expectedPath, list.SelectedPath, ignoreCase: true);

                list.SetSortDirection(ascending: false);
                Assert.True(list.VirtualMode);
                Assert.Equal(expectedPath, list.SelectedPath, ignoreCase: true);

                list.SelectAllItems();
                Assert.Equal(fileCount, list.SelectedPaths.Count);

                list.ApplyShellDisplaySettings(
                    compactMode: false,
                    showItemCheckBoxes: true,
                    showFileExtensions: true,
                    showHiddenItems: true);
                Assert.True(list.VirtualMode);
                Assert.Equal(fileCount, list.Items.Count);

                list.ApplyShellDisplaySettings(
                    compactMode: false,
                    showItemCheckBoxes: false,
                    showFileExtensions: true,
                    showHiddenItems: true);
                Assert.True(list.VirtualMode);

                list.CreateNewFolderAndBeginRename();
                renameRequested = true;
            }
            catch (Exception ex)
            {
                completed.TrySetException(ex);
                form.Close();
            }
        };
        timer.Start();
        Application.Run(form);
    }

    private static Task RunInStaAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var completed = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                action();
                completed.TrySetResult(true);
            }
            catch (Exception ex)
            {
                completed.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "MultiExplorer.VirtualFilterListTest",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task;
    }
}

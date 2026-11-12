using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

public sealed class ManagedDetailsRenameTests
{
    [Theory]
    [InlineData("test.txt", false, true, "test")]
    [InlineData("document.v2.txt", false, true, "document.v2")]
    [InlineData("README", false, true, "README")]
    [InlineData(".gitignore", false, true, ".gitignore")]
    [InlineData("Folder.txt", true, true, "Folder.txt")]
    [InlineData("test.txt", false, false, "test")]
    public async Task NativeClickRename_SelectsBasenameOfFiles(
        string name, bool directory, bool extensionsVisible, string selectedText)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.NativeRenameSelection.");
        try
        {
            string path = Path.Combine(root.FullName, name);
            if (directory) Directory.CreateDirectory(path);
            else await File.WriteAllTextAsync(path, "Rename selection");
            await RunOnStaFormAsync(async form =>
            {
                using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
                form.Controls.Add(list);
                list.ApplyShellDisplaySettings(compactMode: true, showItemCheckBoxes: false,
                    showFileExtensions: extensionsVisible, showHiddenItems: true);
                list.ShowDirectory(root.FullName, showHiddenItems: true);
                await WaitUntilAsync(() => list.HasCompletedLoad(root.FullName));
                ListViewItem item = Assert.Single(list.Items.Cast<ListViewItem>());
                item.Selected = true;
                item.Focused = true;
                list.Focus();
                // A delayed mouse click starts native label editing directly.
                item.BeginEdit();
                IntPtr editor = GetEditor(list);
                Assert.NotEqual(IntPtr.Zero, editor);
                await Task.Delay(50);
                long selection = NativeMethods.SendMessageI(editor,
                    0x00B0 /* EM_GETSEL */, IntPtr.Zero, IntPtr.Zero).ToInt64();
                Assert.Equal(0, (int)(selection & 0xFFFF));
                Assert.Equal(selectedText.Length, (int)((selection >> 16) & 0xFFFF));
                Assert.Equal(selectedText, item.Text[..selectedText.Length]);
                NativeMethods.SendMessageI(editor, 0x0100,
                    (IntPtr)Keys.Escape, (IntPtr)1);
                await WaitUntilAsync(() => GetEditor(list) == IntPtr.Zero);
                Assert.True(directory ? Directory.Exists(path) : File.Exists(path));
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(root.FullName);
            root.Delete(recursive: true);
        }
    }

    public static IEnumerable<object[]> RenameViewportCases =>
        Enumerable.Range(0, 4).SelectMany(mode => new[] { false, true }
            .SelectMany(directory => new[] { 96, 144, 192, 240 }
                .Select(dpi => new object[] { mode, directory, dpi })));

    [Theory]
    [MemberData(nameof(RenameViewportCases))]
    public async Task Rename_KeepsScrolledRowAtTheSamePosition(int mode, bool directory, int dpi)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RenameViewport.");
        int count = mode == 1 ? 520 : 100;
        string Name(int index) => directory ? $"f-{index:D4}" : $"f-{index:D4}.txt";
        string original = Path.Combine(folder.FullName, Name(40));
        string destination = Path.Combine(folder.FullName, directory ? "z-renamed" : "z-renamed.dat");
        try
        {
            for (int index = 0; index < count; index++)
            {
                string path = Path.Combine(folder.FullName, Name(index));
                if (directory) Directory.CreateDirectory(path);
                else await File.WriteAllTextAsync(path, "rename contents");
                var modified = new DateTime(2025, 1, 1, 12, 0, 0);
                if (directory) Directory.SetLastWriteTime(path, modified);
                else File.SetLastWriteTime(path, modified);
            }
            await RunOnStaFormAsync(async form =>
            {
                form.ClientSize = new Size(900 * dpi / 96, 450 * dpi / 96);
                using var font = new Font("Segoe UI", 9f * dpi / 96);
                using var list = new ManagedDetailsListView
                {
                    Dock = DockStyle.Fill, CheckBoxes = mode == 2, Font = font,
                };
                form.Controls.Add(list);
                typeof(Control).GetField("_deviceDpi",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(list, dpi);
                bool direct3D = mode is 1 or 2;
                if (direct3D) list.SetDirect3DRendering(true);
                if (mode == 3) list.GroupBy(ManagedDetailsGroupColumn.Name);
                if (mode == 2) list.SetSortState("DateModified", ascending: false);
                list.ShowDirectory(folder.FullName, showHiddenItems: true);
                await WaitUntilAsync(() => list.HasCompletedLoad(folder.FullName)
                    && (!direct3D || list.Direct3DRenderingActive));
                int originalIndex = FindItem(list, original);
                ListViewItem item = list.Items[originalIndex];
                item.Selected = true;
                item.Focused = true;
                list.Focus();
                list.TopItem = list.Items[originalIndex - 5];
                Rectangle bounds = list.GetItemRect(originalIndex);
                Assert.InRange(bounds.Top, 1, list.ClientSize.Height - bounds.Height);
                int scroll = NativeMethods.GetScrollPos(list.Handle, NativeMethods.SB_VERT);
                Assert.True(scroll > 0);
                int topIndex = list.TopItem!.Index;
                void AssertViewport(string path)
                {
                    Assert.Equal(originalIndex, FindItem(list, path));
                    Assert.Equal(bounds.Top, list.GetItemRect(originalIndex).Top);
                    Assert.Equal(scroll, NativeMethods.GetScrollPos(list.Handle, NativeMethods.SB_VERT));
                    Assert.Equal(topIndex, list.TopItem!.Index);
                }
                list.RenameRequested += (_, e) =>
                {
                    if (directory) Directory.Move(e.Path, destination);
                    else File.Move(e.Path, destination);
                    e.RenamedPath = destination;
                };
                using var observer = new RowResetObserver(list.Handle);
                list.BeginRename();
                IntPtr editor = GetEditor(list);
                Assert.NotEqual(IntPtr.Zero, editor);
                AssertViewport(original);
                IntPtr name = Marshal.StringToHGlobalUni(Path.GetFileName(destination));
                try { NativeMethods.SendMessageI(editor, 0x000C, IntPtr.Zero, name); }
                finally { Marshal.FreeHGlobal(name); }
                NativeMethods.SendMessageI(editor, 0x0100, (IntPtr)Keys.Enter, (IntPtr)1);
                await WaitUntilAsync(() => GetEditor(list) == IntPtr.Zero
                    && list.SelectedPath == destination && list.HasCompletedLoad(folder.FullName));
                await Task.Delay(600);
                AssertViewport(destination);
                Assert.Equal(0, observer.Resets);
                list.Reload(showHiddenItems: true);
                await WaitUntilAsync(() => list.HasCompletedLoad(folder.FullName));
                AssertViewport(destination);
                Assert.Equal(0, observer.Resets);
                if (mode == 2)
                {
                    // Unrelated metadata changes must still honor Date modified
                    // sorting while the renamed row's placement is retained.
                    string changedPath = Path.Combine(folder.FullName, Name(80));
                    var modified = new DateTime(2026, 1, 1, 12, 0, 0);
                    if (directory) Directory.SetLastWriteTime(changedPath, modified);
                    else File.SetLastWriteTime(changedPath, modified);
                    DirectorySnapshotCache.Invalidate(folder.FullName);
                    list.Reload(showHiddenItems: true);
                    await WaitUntilAsync(() => list.HasCompletedLoad(folder.FullName));
                    Assert.Equal(0, FindItem(list, changedPath));
                    Assert.Equal(destination, list.SelectedPath);
                }
                // F5 must still apply the active sort and grouping after the
                // rename, including when the sorted snapshot was cached.
                list.ResetRenameRowOrder();
                list.Reload(showHiddenItems: true);
                await WaitUntilAsync(() => list.HasCompletedLoad(folder.FullName));
                if (mode != 2) Assert.Equal(count - 1, FindItem(list, destination));
                Assert.Equal(destination, list.SelectedPath);
                if (mode != 2)
                {
                    // Sort and group commands still use the current names.
                    if (mode == 3) list.SetGroupDirection(ascending: false);
                    list.SetSortDirection(ascending: false);
                    Assert.Equal(0, FindItem(list, destination));
                }
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    public static IEnumerable<object[]> RenameCases =>
        Enumerable.Range(0, 4).SelectMany(mode => new[] { false, true }
            .SelectMany(directory => new[] { false, true }
                .Select(cancel => new object[] { mode, directory, cancel })));

    [Theory]
    [MemberData(nameof(RenameCases))]
    public async Task Rename_KeepsExistingRowsThroughEditingAndWatcherNotifications(
        int mode, bool directory, bool cancel)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RenameRows.");
        string original = Path.Combine(folder.FullName, directory ? "middle folder" : "middle.txt");
        string destination = Path.Combine(folder.FullName, directory ? "renamed folder" : "renamed.dat");
        if (directory) Directory.CreateDirectory(original);
        else await File.WriteAllTextAsync(original, "rename contents");
        int count = mode == 1 ? 520 : 60;
        for (int index = 0; index < count; index++)
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, $"file-{index:D4}.txt"), "");
        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var list = new ManagedDetailsListView { Dock = DockStyle.Fill, CheckBoxes = mode == 2 };
                form.Controls.Add(list);
                if (mode == 3) list.GroupBy(ManagedDetailsGroupColumn.Name);
                list.SetSortDirection(ascending: mode % 2 == 0);
                list.ShowDirectory(folder.FullName, showHiddenItems: true);
                await WaitUntilAsync(() => list.HasCompletedLoad(folder.FullName));
                int originalIndex = FindItem(list, original);
                ListViewItem originalItem = list.Items[originalIndex];
                ListViewItem unaffectedItem = list.Items[originalIndex == 0 ? 1 : 0];
                string unaffectedPath = (string)unaffectedItem.Tag!;
                originalItem.Selected = true;
                originalItem.Focused = true;
                originalItem.EnsureVisible();
                list.Focus();
                int rowTop = list.GetItemRect(originalIndex).Top;
                int scroll = NativeMethods.GetScrollPos(list.Handle, NativeMethods.SB_VERT);
                list.CommandRequested += (_, command) =>
                {
                    Assert.Equal(CommandBar.Cmd.Rename, command);
                    list.BeginRename();
                };
                int renames = 0;
                list.RenameRequested += (_, e) =>
                {
                    Assert.Equal(original, e.Path);
                    Assert.Equal(Path.GetFileName(destination), e.NewName);
                    if (directory) Directory.Move(e.Path, destination);
                    else File.Move(e.Path, destination);
                    e.RenamedPath = destination;
                    renames++;
                };

                using var observer = new RowResetObserver(list.Handle);
                IntPtr originalHandle = list.Handle;
                var key = Message.Create(list.Handle, 0x0100, (IntPtr)Keys.F2, (IntPtr)1);
                if (!list.PreProcessMessage(ref key))
                    NativeMethods.SendMessageI(key.HWnd, (uint)key.Msg, key.WParam, key.LParam);
                IntPtr editor = GetEditor(list);
                Assert.NotEqual(IntPtr.Zero, editor);
                Assert.True(NativeMethods.IsWindowVisible(editor));
                Assert.Equal(mode == 1, list.VirtualMode);
                Assert.Equal(0, observer.Resets);
                Assert.Equal(rowTop, list.GetItemRect(originalIndex).Top);
                Assert.Equal(scroll, NativeMethods.GetScrollPos(list.Handle, NativeMethods.SB_VERT));

                // A reload already in flight must not replace the rows or close
                // the editor. Cancellation must also leave the rows untouched.
                list.Reload(showHiddenItems: true);
                await WaitUntilAsync(() => list.HasCompletedLoad(folder.FullName));
                Assert.Equal(editor, GetEditor(list));
                Assert.Equal(0, observer.Resets);

                IntPtr name = Marshal.StringToHGlobalUni(Path.GetFileName(destination));
                try { NativeMethods.SendMessageI(editor, 0x000C, IntPtr.Zero, name); }
                finally { Marshal.FreeHGlobal(name); }
                NativeMethods.SendMessageI(editor, 0x0100,
                    (IntPtr)(cancel ? Keys.Escape : Keys.Enter), (IntPtr)1);
                string expectedPath = cancel ? original : destination;
                await WaitUntilAsync(() => GetEditor(list) == IntPtr.Zero
                    && list.SelectedPath == expectedPath && list.HasCompletedLoad(folder.FullName));
                await Task.Delay(750); // Include the debounced rename watcher.
                Assert.Equal(0, observer.Resets);
                Assert.Equal(originalHandle, list.Handle);
                Assert.Equal(mode == 1, list.VirtualMode);
                Assert.Equal(expectedPath, list.SelectedPath);
                Assert.Equal(originalIndex, FindItem(list, expectedPath));
                Assert.Equal(rowTop, list.GetItemRect(originalIndex).Top);
                Assert.Equal(scroll, NativeMethods.GetScrollPos(list.Handle, NativeMethods.SB_VERT));
                Assert.Equal(cancel ? 0 : 1, renames);
                Assert.Equal(cancel, Path.Exists(original));
                Assert.Equal(!cancel, Path.Exists(destination));
                Assert.Equal(directory ? "Folder" : cancel ? "TXT file" : "DAT file",
                    list.Items[FindItem(list, expectedPath)].SubItems[2].Text);
                if (!list.VirtualMode)
                {
                    Assert.Same(originalItem, list.Items[FindItem(list, expectedPath)]);
                    Assert.Same(unaffectedItem, list.Items[FindItem(list, unaffectedPath)]);
                }
                if (mode == 3)
                    Assert.All(list.Groups.Cast<ListViewGroup>(), group => Assert.NotEmpty(group.Items));

                // A later duplicate notification should preserve the same rows.
                list.Reload(showHiddenItems: true);
                await WaitUntilAsync(() => list.HasCompletedLoad(folder.FullName));
                Assert.Equal(0, observer.Resets);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    private static int FindItem(ListView list, string path) => Enumerable.Range(0, list.Items.Count)
        .Single(index => string.Equals(list.Items[index].Tag as string, path, StringComparison.Ordinal));

    private static IntPtr GetEditor(ListView list) => NativeMethods.SendMessageI(
        list.Handle, NativeMethods.LVM_GETEDITCONTROL, IntPtr.Zero, IntPtr.Zero);

    private sealed class RowResetObserver : NativeWindow, IDisposable
    {
        internal RowResetObserver(IntPtr handle) => AssignHandle(handle);
        internal int Resets { get; private set; }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x1009 /* LVM_DELETEALLITEMS */
                || (message.Msg == 0x102F /* LVM_SETITEMCOUNT */ && message.WParam == IntPtr.Zero))
                Resets++;
            base.WndProc(ref message);
        }

        public void Dispose() => ReleaseHandle();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }

    private static async Task RunOnStaFormAsync(Func<Form, Task> action)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form
                {
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-30000, -30000),
                    ClientSize = new Size(800, 400),
                    AutoScaleDimensions = new SizeF(96f, 96f),
                    AutoScaleMode = AutoScaleMode.Dpi,
                };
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
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(90));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}

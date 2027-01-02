using System.Reflection;

namespace MultiExplorer.Tests;

public sealed class ManagedFolderSizeShortcutTests
{
    [Fact]
    public async Task AltShiftEnter_CalculatesRecursiveFolderSizeOnlyInTheInvokedPane()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.FolderSizeShortcut.");
        string selectedFolder = Directory.CreateDirectory(
            Path.Combine(root.FullName, "selected")).FullName;
        string nestedFolder = Directory.CreateDirectory(
            Path.Combine(selectedFolder, "nested")).FullName;
        string siblingFolder = Directory.CreateDirectory(
            Path.Combine(root.FullName, "sibling")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(selectedFolder, "first.bin"), new byte[400]);
        await File.WriteAllBytesAsync(Path.Combine(nestedFolder, "second.bin"), new byte[600]);
        await File.WriteAllBytesAsync(Path.Combine(siblingFolder, "other.bin"), new byte[9_000]);

        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var firstPane = new ManagedDetailsListView
                {
                    Bounds = new Rectangle(0, 0, 390, 450),
                };
                using var secondPane = new ManagedDetailsListView
                {
                    Bounds = new Rectangle(400, 0, 390, 450),
                };
                form.Controls.AddRange([firstPane, secondPane]);
                firstPane.ShowDirectory(root.FullName, showHiddenItems: true);
                secondPane.ShowDirectory(root.FullName, showHiddenItems: true);
                await WaitUntilAsync(() => firstPane.HasCompletedLoad(root.FullName)
                    && secondPane.HasCompletedLoad(root.FullName));

                ListViewItem selected = FindItem(firstPane, selectedFolder);
                selected.Selected = true;
                selected.Focused = true;
                firstPane.Focus();
                var key = new KeyEventArgs(Keys.Alt | Keys.Shift | Keys.Enter);
                typeof(ManagedDetailsListView).GetMethod("OnKeyDown",
                    BindingFlags.Instance | BindingFlags.NonPublic, null,
                    [typeof(object), typeof(KeyEventArgs)], null)!.Invoke(firstPane,
                    [firstPane, key]);

                Assert.True(key.Handled);
                Assert.True(key.SuppressKeyPress);
                int sizeColumn = FindColumn(firstPane, "Size");
                await WaitUntilAsync(() => FindItem(firstPane, selectedFolder)
                    .SubItems[sizeColumn].Text == "1000 B");

                Assert.Equal("1000 B", FindItem(firstPane, selectedFolder)
                    .SubItems[sizeColumn].Text);
                Assert.Equal(string.Empty, FindItem(secondPane, selectedFolder)
                    .SubItems[FindColumn(secondPane, "Size")].Text);
                Assert.Equal(string.Empty, FindItem(firstPane, siblingFolder)
                    .SubItems[sizeColumn].Text);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(root.FullName);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AltShiftEnter_FromTheMessageLoop_CalculatesTheSelectedFolderSize()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.FolderSizeKey.");
        string selectedFolder = Directory.CreateDirectory(
            Path.Combine(root.FullName, "selected")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(selectedFolder, "first.bin"), new byte[700]);

        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var pane = new ManagedDetailsListView { Bounds = new Rectangle(0, 0, 390, 450) };
                form.Controls.Add(pane);
                pane.ShowDirectory(root.FullName, showHiddenItems: true);
                await WaitUntilAsync(() => pane.HasCompletedLoad(root.FullName));
                ListViewItem selected = FindItem(pane, selectedFolder);
                selected.Selected = true;
                selected.Focused = true;
                pane.Focus();
                await WaitUntilAsync(() => pane.Focused);

                // Deliver a real WM_SYSKEYDOWN through the message loop with
                // Alt and Shift held, as Windows does for the keyboard shortcut.
                byte[] original = new byte[256];
                Assert.True(NativeMethods.GetKeyboardState(original));
                try
                {
                    byte[] keyboard = new byte[256];
                    keyboard[(int)Keys.Menu] = 0x80;
                    keyboard[(int)Keys.ShiftKey] = 0x80;
                    Assert.True(NativeMethods.SetKeyboardState(keyboard));
                    const int contextCode = 1 << 29; // Alt is down
                    Assert.True(NativeMethods.PostMessage(pane.Handle, 0x0104 /* WM_SYSKEYDOWN */,
                        (IntPtr)Keys.Return, (IntPtr)(contextCode | 1)));
                    int sizeColumn = FindColumn(pane, "Size");
                    await WaitUntilAsync(() => FindItem(pane, selectedFolder)
                        .SubItems[sizeColumn].Text == "700 B");
                }
                finally { NativeMethods.SetKeyboardState(original); }
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(root.FullName);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CalculatedFolderSize_SurvivesAndUpdatesAfterFilesChange()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.FolderSizeChange.");
        string selectedFolder = Directory.CreateDirectory(
            Path.Combine(root.FullName, "selected")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(selectedFolder, "first.bin"), new byte[400]);

        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var pane = new ManagedDetailsListView { Bounds = new Rectangle(0, 0, 390, 450) };
                form.Controls.Add(pane);
                pane.ShowDirectory(root.FullName, showHiddenItems: true);
                await WaitUntilAsync(() => pane.HasCompletedLoad(root.FullName));
                ListViewItem selected = FindItem(pane, selectedFolder);
                selected.Selected = true;
                selected.Focused = true;
                var key = new KeyEventArgs(Keys.Alt | Keys.Shift | Keys.Enter);
                typeof(ManagedDetailsListView).GetMethod("OnKeyDown",
                    BindingFlags.Instance | BindingFlags.NonPublic, null,
                    [typeof(object), typeof(KeyEventArgs)], null)!.Invoke(pane, [pane, key]);
                int sizeColumn = FindColumn(pane, "Size");
                await WaitUntilAsync(() => FindItem(pane, selectedFolder).SubItems[sizeColumn].Text == "400 B");

                // Changing the folder's contents reloads its rows; the size must
                // not disappear, and it must follow the new contents.
                await File.WriteAllBytesAsync(Path.Combine(selectedFolder, "second.bin"), new byte[300]);
                await File.WriteAllBytesAsync(Path.Combine(root.FullName, "sibling.txt"), new byte[10]);
                await WaitUntilAsync(() => pane.Items.Cast<ListViewItem>()
                    .Any(item => string.Equals(item.Tag as string, Path.Combine(root.FullName, "sibling.txt"),
                        StringComparison.OrdinalIgnoreCase)));
                Assert.NotEqual(string.Empty, FindItem(pane, selectedFolder).SubItems[sizeColumn].Text);
                await WaitUntilAsync(() => FindItem(pane, selectedFolder).SubItems[sizeColumn].Text == "700 B");
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(root.FullName);
            root.Delete(recursive: true);
        }
    }

    private static ListViewItem FindItem(ManagedDetailsListView list, string path) =>
        list.Items.Cast<ListViewItem>().Single(item =>
            string.Equals(item.Tag as string, path, StringComparison.OrdinalIgnoreCase));

    private static int FindColumn(ManagedDetailsListView list, string text) =>
        list.Columns.Cast<ColumnHeader>().Select((column, index) => (column, index))
            .Single(pair => pair.column.Text == text).index;

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
            await Task.Delay(20, timeout.Token);
    }
}

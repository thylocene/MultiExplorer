using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class FolderTabDropTests
{
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.NonPublic;
    private const DragDropEffects ExplorerEffects =
        DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplorerDrop_OpensFoldersAtDropPositionInTheReceivingPane(bool rightPane)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.FolderTabDrop.");
        try
        {
            string leftPath = Directory.CreateDirectory(Path.Combine(root.FullName, "left")).FullName;
            string rightPath = Directory.CreateDirectory(Path.Combine(root.FullName, "right")).FullName;
            string first = Directory.CreateDirectory(Path.Combine(root.FullName, "first")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(root.FullName, "second")).FullName;
            string file = Path.Combine(first, "keep.txt");
            await File.WriteAllTextAsync(file, "source remains intact");
            await RunOnStaFormAsync(async form =>
            {
                using var left = new PanelView { Dock = DockStyle.Left, Width = 450 };
                using var right = new PanelView { Dock = DockStyle.Fill };
                form.Controls.AddRange([right, left]);
                left.Launch([leftPath]);
                right.Launch([rightPath]);
                PanelView target = rightPane ? right : left;
                PanelView other = rightPane ? left : right;
                string original = target.CurrentPath();
                string otherOriginal = other.CurrentPath();
                target.SetMaximumTabsPerPane(3);
                var tabs = target.Controls.OfType<TabBar>().Single();
                PaintTabs(tabs);
                var data = new DataObject(DataFormats.FileDrop,
                    new[] { first, file, Path.Combine(root.FullName, "missing"), second,
                        first + Path.DirectorySeparatorChar });
                DragEventArgs hover = Drag(data, tabs, tabs.Width - 4, ExplorerEffects, 4);
                RaiseDrag(tabs, "OnDragEnter", hover);
                Assert.Equal(DragDropEffects.Link, hover.Effect);
                var drop = Drag(data, tabs, 2, ExplorerEffects, 4);
                RaiseDrag(tabs, "OnDragDrop", drop);
                Assert.Equal(DragDropEffects.Link, drop.Effect);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (target.GetAllPaths().Count != 3)
                    await Task.Delay(20, timeout.Token);
                Assert.Equal([first, second, original], target.GetAllPaths(), StringComparer.OrdinalIgnoreCase);
                Assert.Equal(1, target.ActiveTabIndex);
                Assert.Equal([otherOriginal], other.GetAllPaths(), StringComparer.OrdinalIgnoreCase);
                Assert.Equal(-1, typeof(TabBar).GetField("_dropIndex", InstanceFlags)!.GetValue(tabs));
                Assert.Equal("source remains intact", await File.ReadAllTextAsync(file));
                Assert.Empty(Directory.EnumerateFileSystemEntries(leftPath));
                Assert.Empty(Directory.EnumerateFileSystemEntries(rightPath));
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(ExplorerEffects, 0, DragDropEffects.Link)]
    [InlineData(ExplorerEffects, 4, DragDropEffects.Link)]
    [InlineData(ExplorerEffects, 8, DragDropEffects.Link)]
    [InlineData(DragDropEffects.Copy | DragDropEffects.Move, 4, DragDropEffects.Copy)]
    [InlineData(DragDropEffects.Move, 0, DragDropEffects.None)]
    [InlineData(DragDropEffects.None, 0, DragDropEffects.None)]
    public async Task ExplorerDrop_NeverReportsMoveToTheSource(
        DragDropEffects allowed, int keys, DragDropEffects expected)
    {
        await RunOnStaFormAsync(form =>
        {
            using var tabs = new TabBar { Width = 600 };
            form.Controls.Add(tabs);
            tabs.SetTabs(["Existing"], [Environment.SystemDirectory], 0);
            PaintTabs(tabs);
            int opened = 0;
            tabs.FolderDropRequested += (_, _) => opened++;
            var data = new DataObject(DataFormats.FileDrop, new[] { Environment.SystemDirectory });
            foreach (string method in new[] { "OnDragEnter", "OnDragOver", "OnDragDrop" })
            {
                var drag = Drag(data, tabs, 40, allowed, keys);
                RaiseDrag(tabs, method, drag);
                Assert.Equal(expected, drag.Effect);
            }
            Assert.Equal(expected == DragDropEffects.None ? 0 : 1, opened);
            tabs.MaximumTabs = 1;
            var full = Drag(data, tabs, 40, allowed, keys);
            RaiseDrag(tabs, "OnDragDrop", full);
            Assert.Equal(DragDropEffects.None, full.Effect);
            var text = Drag(new DataObject(DataFormats.Text, "not a folder drop"), tabs, 40, allowed, keys);
            tabs.MaximumTabs = 10;
            RaiseDrag(tabs, "OnDragEnter", text);
            Assert.Equal(DragDropEffects.None, text.Effect);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task FolderResolution_EnforcesCapacityAndIgnoresFiles()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.FolderTabLimit.");
        try
        {
            string first = Directory.CreateDirectory(Path.Combine(root.FullName, "first")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(root.FullName, "second")).FullName;
            string file = Path.Combine(root.FullName, "file.txt");
            await File.WriteAllTextAsync(file, "keep");
            await RunOnStaFormAsync(async form =>
            {
                using var pane = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(pane);
                pane.Launch([root.FullName]);
                pane.SetMaximumTabsPerPane(2);
                Assert.Equal(0, await pane.OpenDroppedFoldersAsync([file, "relative", string.Empty], 0));
                Assert.Equal(1, await pane.OpenDroppedFoldersAsync([first, second], 0));
                Assert.Equal([first, root.FullName], pane.GetAllPaths(), StringComparer.OrdinalIgnoreCase);
                Assert.Equal(0, await pane.OpenDroppedFoldersAsync([second], 0));
                Assert.Equal(2, pane.GetAllPaths().Count);
                Assert.True(Directory.Exists(second));
                Assert.Equal("keep", await File.ReadAllTextAsync(file));
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task ClosingThePane_CancelsPendingFolderTabs()
    {
        await RunOnStaFormAsync(async form =>
        {
            using var pane = new PanelView();
            form.Controls.Add(pane);
            Task<int> pending = pane.OpenDroppedFoldersAsync([Environment.SystemDirectory], 0);
            pane.Dispose();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.Empty(pane.GetAllPaths());
        });
    }

    [Fact]
    public async Task OverflowScrollButton_AcceptsExplorerFolderDrop()
    {
        await RunOnStaFormAsync(form =>
        {
            using var tabs = new TabBar { Width = 400, MaximumTabs = 20 };
            form.Controls.Add(tabs);
            tabs.SetTabs(Enumerable.Range(1, 10).Select(i => $"Folder number {i}").ToArray(),
                Enumerable.Repeat(Environment.SystemDirectory, 10).ToArray(), 0);
            PaintTabs(tabs);
            Control scroll = tabs.Controls["scrollTabsRight"]!;
            Assert.True(scroll.Visible);
            FolderTabDropRequestedEventArgs? request = null;
            tabs.FolderDropRequested += (_, e) => request = e;
            var data = new DataObject(DataFormats.FileDrop, new[] { Environment.SystemDirectory });
            var enter = Drag(data, scroll, 2, ExplorerEffects, 0);
            RaiseDrag(scroll, "OnDragEnter", enter);
            Assert.Equal(DragDropEffects.Link, enter.Effect);
            var drop = Drag(data, scroll, 2, ExplorerEffects, 0);
            RaiseDrag(scroll, "OnDragDrop", drop);
            Assert.Equal(DragDropEffects.Link, drop.Effect);
            Assert.NotNull(request);
            Assert.Equal(Environment.SystemDirectory, Assert.Single(request.Paths));
            Assert.InRange(request.TargetIndex, 0, 10);
            return Task.CompletedTask;
        });
    }

    private static DragEventArgs Drag(IDataObject data, Control control, int x,
        DragDropEffects allowed, int keys)
    {
        Point point = control.PointToScreen(new Point(x, control.Height / 2));
        return new DragEventArgs(data, keys, point.X, point.Y, allowed, DragDropEffects.None);
    }

    private static void RaiseDrag(Control control, string method, DragEventArgs e) =>
        control.GetType().GetMethod(method, InstanceFlags)!.Invoke(control, [e]);

    private static void PaintTabs(TabBar tabs)
    {
        using var bitmap = new Bitmap(tabs.Width, tabs.Height);
        using Graphics graphics = Graphics.FromImage(bitmap);
        typeof(TabBar).GetMethod("OnPaint", InstanceFlags)!.Invoke(tabs,
            [new PaintEventArgs(graphics, tabs.ClientRectangle)]);
    }

    private static async Task RunOnStaFormAsync(Func<Form, Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form
                {
                    Width = 1000, Height = 500, ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000),
                };
                form.Shown += async (_, _) =>
                {
                    try { await action(form); completed.TrySetResult(); }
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
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(25));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}

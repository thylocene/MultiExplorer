using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class FilteredRenameNavigationTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rename_NavigatesBothDirectionsWithoutClosingOrRefiltering(bool reverse, bool cancel)
    {
        await WithFilterAsync(async (panel, list, filter) =>
        {
            string[] original = Enumerable.Range(0, list.Items.Count).Select(i => (string)list.Items[i].Tag!).ToArray();
            list.Items[1].Selected = true;
            list.Items[1].Focused = true;
            list.Focus();
            RenameTestKeys.Dispatch(list, list.Handle, Keys.F2);
            TextBox editor = Editor(panel)!;
            Assert.NotNull(editor);
            string firstDestination = Path.Combine(Path.GetDirectoryName(original[1])!, "renamed-first.txt");
            editor.Text = Path.GetFileName(firstDestination);
            RenameTestKeys.Dispatch(editor, editor.Handle, Keys.Tab, reverse ? Keys.Shift : Keys.None);
            int next = reverse ? 0 : 2;
            await UntilAsync(() => Editor(panel) is { ReadOnly: false }
                && list.FocusedItem?.Tag as string == original[next]);
            Assert.True(list.Visible);
            Assert.Equal("match", filter.Text);
            Assert.Equal(3, list.Items.Count);
            Assert.Equal(firstDestination, list.Items[1].Tag);
            Assert.True(File.Exists(firstDestination));
            editor = Editor(panel)!;
            string nextDestination = Path.Combine(Path.GetDirectoryName(original[next])!,
                Directory.Exists(original[next]) ? "renamed-folder" : "renamed-next.txt");
            editor.Text = Path.GetFileName(nextDestination);
            RenameTestKeys.Dispatch(editor, editor.Handle, cancel ? Keys.Escape : Keys.Enter);
            await UntilAsync(() => Editor(panel) is null);
            Assert.True(list.Visible);
            Assert.Equal("match", filter.Text);
            Assert.Equal(cancel, Path.Exists(original[next]));
            Assert.Equal(!cancel, Path.Exists(nextDestination));
            Assert.Equal(3, list.Items.Count);
        });
    }

    [Fact]
    public async Task Rename_CanReverseBackToAnAlreadyRenamedResult()
    {
        await WithFilterAsync(async (panel, list, _) =>
        {
            list.Items[0].Selected = true;
            list.Items[0].Focused = true;
            list.Focus();
            RenameTestKeys.Dispatch(list, list.Handle, Keys.F2);
            TextBox editor = Editor(panel)!;
            editor.Text = "renamed-folder";
            RenameTestKeys.Dispatch(editor, editor.Handle, Keys.Tab);
            await UntilAsync(() => Editor(panel) is { ReadOnly: false } && list.FocusedItem?.Index == 1);
            editor = Editor(panel)!;
            RenameTestKeys.Dispatch(editor, editor.Handle, Keys.Tab, Keys.Shift);
            await UntilAsync(() => Editor(panel) is { ReadOnly: false } && list.FocusedItem?.Index == 0);
            Assert.Equal("renamed-folder", Editor(panel)!.Text);
            RenameTestKeys.Dispatch(Editor(panel)!, Editor(panel)!.Handle, Keys.Escape);
            await UntilAsync(() => Editor(panel) is null);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rename_StopsAtEitherBoundaryWithoutWrapping(bool reverse)
    {
        await WithFilterAsync(async (panel, list, _) =>
        {
            int index = reverse ? 0 : 2;
            list.Items[index].Selected = true;
            list.Items[index].Focused = true;
            list.Focus();
            RenameTestKeys.Dispatch(list, list.Handle, Keys.F2);
            TextBox editor = Editor(panel)!;
            RenameTestKeys.Dispatch(editor, editor.Handle, Keys.Tab, reverse ? Keys.Shift : Keys.None);
            await UntilAsync(() => Editor(panel) is null);
            Assert.Equal(index, list.FocusedItem!.Index);
            Assert.True(list.Visible);
        });
    }

    [Fact]
    public async Task FailedRename_StaysOnCurrentResultAndKeepsEnteredText()
    {
        await WithFilterAsync(async (panel, list, _) =>
        {
            string original = (string)list.Items[1].Tag!;
            list.Items[1].Selected = true;
            list.Items[1].Focused = true;
            list.Focus();
            RenameTestKeys.Dispatch(list, list.Handle, Keys.F2);
            TextBox editor = Editor(panel)!;
            string conflict = list.Items[2].Text;
            editor.Text = conflict;
            RenameTestKeys.Dispatch(editor, editor.Handle, Keys.Tab, Keys.Shift);
            await UntilAsync(() => Editor(panel) is { ReadOnly: false });
            Assert.Equal(original, list.FocusedItem!.Tag);
            Assert.Equal(conflict, Editor(panel)!.Text);
            Assert.True(File.Exists(original));
            RenameTestKeys.Dispatch(Editor(panel)!, Editor(panel)!.Handle, Keys.Escape);
            await UntilAsync(() => Editor(panel) is null);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedMerge_KeepsFilterAndContinuesTabWithoutInterruptingNextEditor(bool finishDuringNextEdit)
    {
        string? mergedSource = null;
        string? mergedDestination = null;
        var service = new FileRenameService(new TestRenameInteraction { ConfirmMerge = true }, (source, destination, _) =>
        {
            mergedSource = source;
            mergedDestination = destination;
            if (!finishDuringNextEdit) Directory.Delete(source, recursive: false);
            return Task.FromResult(true);
        });
        await WithFilterAsync(async (panel, list, filter) =>
        {
            list.Items[0].Selected = true;
            list.Items[0].Focused = true;
            list.Focus();
            RenameTestKeys.Dispatch(list, list.Handle, Keys.F2);
            TextBox editor = Editor(panel)!;
            editor.Text = "match-a-target";
            RenameTestKeys.Dispatch(editor, editor.Handle, Keys.Tab);
            await UntilAsync(() => Editor(panel) is { ReadOnly: false }
                && list.FocusedItem?.Tag as string == Path.Combine(Path.GetDirectoryName(mergedSource!)!, "match-b.txt"));
            Assert.True(list.Visible);
            Assert.Equal("match", filter.Text);
            editor = Editor(panel)!;
            if (finishDuringNextEdit)
            {
                Directory.Delete(mergedSource!, recursive: false);
                panel.OnFileOperationFinished(new FileOperationRequest
                {
                    Kind = FileOperationKind.Move, Sources = [Path.Combine(mergedSource!, "moved.txt")],
                    Destination = mergedDestination, MergeSourceDirectory = mergedSource,
                }, new FileOperationState { Status = FileOperationStatus.Completed });
            }
            await Task.Delay(600);
            Assert.Same(editor, Editor(panel));
            Assert.Equal("match-b.txt", editor.Text);
            Assert.True(list.Visible);
            Assert.Equal("match", filter.Text);
            editor.Text = "renamed-next.txt";
            RenameTestKeys.Dispatch(editor, editor.Handle, Keys.Enter);
            await UntilAsync(() => Editor(panel) is null && list.Items.Count == 3);
            Assert.True(list.Visible);
            Assert.Equal("match", filter.Text);
            Assert.DoesNotContain(Enumerable.Range(0, list.Items.Count), index => list.Items[index].Tag as string == mergedSource);
            Assert.Contains(Enumerable.Range(0, list.Items.Count), index => list.Items[index].Text == "renamed-next.txt");
        }, service, root => Directory.CreateDirectory(Path.Combine(root, "match-a-target")), expectedCount: 4, withHost: true);
    }

    private static TextBox? Editor(PanelView panel) => (TextBox?)typeof(PanelView)
        .GetField("_filterRenameEditor", Instance)!.GetValue(panel);

    private static async Task WithFilterAsync(Func<PanelView, ListView, TextBox, Task> action,
        IFileRenameService? service = null, Action<string>? arrange = null, int expectedCount = 3, bool withHost = false)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.FilterRenameNavigation.");
        Directory.CreateDirectory(Path.Combine(folder.FullName, "match-a-folder"));
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "match-b.txt"), "second");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "match-c.txt"), "third");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "ignore.txt"), "unfiltered");
        arrange?.Invoke(folder.FullName);
        try
        {
            await RunOnStaAsync(async form =>
            {
                var renameService = service ?? new FileRenameService(new TestRenameInteraction(), static (_, _, _) => Task.FromResult(false));
                using var panel = new PanelView(null, renameService: renameService) { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                if (withHost) panel.Launch([folder.FullName], deferNativeBrowser: true);
                var filter = (TextBox)typeof(PanelView).GetField("_filterTextBox", Instance)!.GetValue(panel)!;
                var list = (ListView)typeof(PanelView).GetField("_filterListView", Instance)!.GetValue(panel)!;
                filter.Text = "match";
                var columns = (IReadOnlyList<ManagedDetailsListView.ColumnDefinition>)typeof(PanelView)
                    .GetField("_filterColumns", Instance)!.GetValue(panel)!;
                DirectorySnapshot snapshot = await DirectorySnapshotCache.GetAsync(folder.FullName);
                object items = typeof(PanelView).GetMethod("BuildFilterItems", BindingFlags.Static | BindingFlags.NonPublic)!
                    .Invoke(null, [snapshot, "match", columns, CancellationToken.None, true])!;
                typeof(PanelView).GetMethod("SetFilterItems", Instance)!.Invoke(panel, [items]);
                Assert.True(list.Visible);
                Assert.Equal(expectedCount, list.Items.Count);
                await action(panel, list, filter);
                Assert.Equal("unfiltered", await File.ReadAllTextAsync(Path.Combine(folder.FullName, "ignore.txt")));
            });
        }
        finally { DirectorySnapshotCache.Invalidate(folder.FullName); folder.Delete(recursive: true); }
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }

    private static async Task RunOnStaAsync(Func<Form, Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    Location = new(-30000, -30000), ClientSize = new(1000, 500),
                    AutoScaleDimensions = new(96, 96), AutoScaleMode = AutoScaleMode.Dpi };
                form.Shown += async (_, _) =>
                {
                    try { await action(form); done.TrySetResult(); }
                    catch (Exception ex) { done.TrySetException(ex); }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { done.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}

internal static class RenameTestKeys
{
    internal static void Dispatch(Control owner, IntPtr window, Keys key, Keys modifiers = Keys.None)
    {
        byte[] saved = new byte[256];
        Assert.True(NativeMethods.GetKeyboardState(saved));
        byte[] state = (byte[])saved.Clone();
        foreach (int code in new[] { 0x10, 0x11, 0x12, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5 }) state[code] = 0;
        if (modifiers.HasFlag(Keys.Shift)) state[0x10] = 0x80;
        try
        {
            Assert.True(NativeMethods.SetKeyboardState(state));
            var message = Message.Create(window, 0x0100, (IntPtr)key, (IntPtr)1);
            if (!owner.PreProcessMessage(ref message))
                NativeMethods.SendMessageI(window, (uint)message.Msg, message.WParam, message.LParam);
        }
        finally { Assert.True(NativeMethods.SetKeyboardState(saved)); }
    }
}

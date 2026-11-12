using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class FilterReentryTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RenameThenEscape_AllowsTypingANewFilter(bool merge, bool confirm)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.FilterReentry.");
        Directory.CreateDirectory(Path.Combine(root.FullName, "test-one"));
        string original = Directory.CreateDirectory(Path.Combine(root.FullName, "test-two")).FullName;
        Directory.CreateDirectory(Path.Combine(root.FullName, "keep-folder"));
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                var service = new FileRenameService(new RenameDialogInteraction(form), (source, _, token) => Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    Directory.Delete(source, recursive: false);
                    return true;
                }, token));
                using var panel = new PanelView(null, renameService: service) { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([root.FullName]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                var managed = Field<ManagedDetailsListView>(panel, "_managedDetailsListView");
                var filter = Field<TextBox>(panel, "_filterTextBox");
                var results = Field<ListView>(panel, "_filterListView");
                await UntilAsync(() => managed.Visible && managed.HasCompletedLoad(root.FullName));
                managed.Focus();
                Type("test-");
                await UntilAsync(() => results.Visible && results.VirtualListSize == 2);
                int index = Enumerable.Range(0, results.Items.Count).Single(i => results.Items[i].Tag as string == original);
                results.SelectedIndices.Clear();
                results.Items[index].Selected = true;
                results.Items[index].Focused = true;
                results.Focus();
                RenameTestKeys.Dispatch(results, results.Handle, Keys.F2);
                var editor = Field<TextBox>(panel, "_filterRenameEditor");
                editor.Text = merge ? "test-one" : "test-renamed";
                using var timer = new System.Windows.Forms.Timer { Interval = 20 };
                timer.Tick += (_, _) =>
                {
                    RenameConflictDialog? dialog = Application.OpenForms.OfType<RenameConflictDialog>().FirstOrDefault();
                    if (dialog is { Visible: true })
                        ((Button)dialog.Controls.Find(confirm ? "btnYes" : "btnNo", true).Single()).PerformClick();
                };
                timer.Start();
                RenameTestKeys.Dispatch(editor, editor.Handle, Keys.Enter);
                await UntilAsync(() => typeof(PanelView).GetField("_filterRenameEditor", Hidden)!.GetValue(panel) is null);
                Assert.Equal(merge && !confirm, Directory.Exists(original));
                for (int cycle = 0; cycle < 3; cycle++)
                {
                    Control input = cycle % 2 == 0 ? results : filter;
                    input.Focus();
                    RenameTestKeys.Dispatch(input, input.Handle, Keys.Escape);
                    Assert.False(results.Visible);
                    Assert.Empty(filter.Text);
                    await UntilAsync(() => managed.Visible);
                    Assert.True(managed.ContainsFocus, "Escape must return keyboard focus to the main file list.");
                    Type(cycle % 2 == 0 ? "keep" : "test-");
                    string expected = cycle % 2 == 0 ? "keep" : "test-";
                    await UntilAsync(() => filter.Text == expected && results.Visible
                        && results.VirtualListSize == (expected == "keep" || merge && confirm ? 1 : 2));
                    Assert.All(Enumerable.Range(0, results.Items.Count), index => Assert.Contains(expected, results.Items[index].Text));
                }
            });
        }
        finally { DirectorySnapshotCache.Invalidate(root.FullName); root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FilteringAfterRename_DoesNotWaitForAnEarlierMessageLoopContext(bool nativeColumns)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.FilterContext.");
        Directory.CreateDirectory(Path.Combine(root.FullName, "match-original"));
        Directory.CreateDirectory(Path.Combine(root.FullName, "keep-folder"));
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([root.FullName]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                var managed = Field<ManagedDetailsListView>(panel, "_managedDetailsListView");
                var filter = Field<TextBox>(panel, "_filterTextBox");
                var results = Field<ListView>(panel, "_filterListView");
                await UntilAsync(() => managed.Visible && managed.HasCompletedLoad(root.FullName));
                filter.Text = "match";
                await UntilAsync(() => results.VirtualListSize == 1);
                results.Items[0].Selected = true;
                results.Items[0].Focused = true;
                results.Focus();
                RenameTestKeys.Dispatch(results, results.Handle, Keys.F2);
                var editor = Field<TextBox>(panel, "_filterRenameEditor");
                editor.Text = "match-renamed";
                RenameTestKeys.Dispatch(editor, editor.Handle, Keys.Enter);
                await UntilAsync(() => typeof(PanelView).GetField("_filterRenameEditor", Hidden)!.GetValue(panel) is null);
                RenameTestKeys.Dispatch(results, results.Handle, Keys.Escape);

                // The Shell and modal dialogs run nested message loops. Filter
                // completion must use the panel's live UI handle, independently
                // of whichever synchronization context is left on the thread.
                if (nativeColumns) managed.Visible = false;
                filter.Text = "keep";
                Field<System.Windows.Forms.Timer>(panel, "_filterDebounce").Stop();
                DirectorySnapshotCache.Invalidate(root.FullName);
                var gate = new DeferredContext();
                SynchronizationContext? previous = SynchronizationContext.Current;
                Task load;
                SynchronizationContext.SetSynchronizationContext(gate);
                try
                {
                    load = (Task)typeof(PanelView).GetMethod("PopulateFilterListAsync", Hidden)!
                        .Invoke(panel, ["keep"])!;
                }
                finally { SynchronizationContext.SetSynchronizationContext(previous); }
                try
                {
                    await Task.WhenAny(load, gate.Posted).WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.True(load.IsCompleted, "Filtering is waiting for an earlier message loop instead of the live panel.");
                    await load;
                    Assert.Equal(1, results.VirtualListSize);
                    Assert.Equal("keep-folder", results.Items[0].Text);
                }
                finally
                {
                    if (gate.Posted.IsCompleted)
                    {
                        gate.Resume();
                        await load.WaitAsync(TimeSpan.FromSeconds(5));
                    }
                }
            });
        }
        finally { DirectorySnapshotCache.Invalidate(root.FullName); root.Delete(recursive: true); }
    }

    [Fact]
    public async Task TabRenamesInAScrolledFilter_AllowRepeatedNewQueries()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.FilterTabReentry.");
        const int folderCount = 2048;
        for (int index = 0; index < folderCount; index++)
            Directory.CreateDirectory(Path.Combine(root.FullName, $"author-{index:D4}_"));
        Directory.CreateDirectory(Path.Combine(root.FullName, "keep-folder"));
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([root.FullName]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                var managed = Field<ManagedDetailsListView>(panel, "_managedDetailsListView");
                var filter = Field<TextBox>(panel, "_filterTextBox");
                var results = Field<ListView>(panel, "_filterListView");
                await UntilAsync(() => managed.Visible && managed.HasCompletedLoad(root.FullName));
                managed.Focus();
                Type("_");
                await UntilAsync(() => results.Visible && results.VirtualListSize == folderCount);
                int first = folderCount - 32;
                results.Items[first].Selected = true;
                results.Items[first].Focused = true;
                results.Items[first].EnsureVisible();
                results.Focus();
                RenameTestKeys.Dispatch(results, results.Handle, Keys.F2);
                for (int index = first; index < first + 12; index++)
                {
                    var editor = Field<TextBox>(panel, "_filterRenameEditor");
                    Assert.Equal($"author-{index:D4}_", editor.Text);
                    object session = Field<object>(panel, "_filterRenameSession");
                    editor.Text = editor.Text.TrimEnd('_');
                    RenameTestKeys.Dispatch(editor, editor.Handle, Keys.Tab);
                    await UntilAsync(() => !ReferenceEquals(session,
                        typeof(PanelView).GetField("_filterRenameSession", Hidden)!.GetValue(panel)));
                }
                var finalEditor = Field<TextBox>(panel, "_filterRenameEditor");
                RenameTestKeys.Dispatch(finalEditor, finalEditor.Handle, Keys.Escape);
                for (int cycle = 0; cycle < 4; cycle++)
                {
                    results.Focus();
                    RenameTestKeys.Dispatch(results, results.Handle, Keys.Escape);
                    Assert.False(results.Visible);
                    Assert.Empty(filter.Text);
                    string query = cycle % 2 == 0 ? "keep" : "_";
                    int count = cycle % 2 == 0 ? 1 : folderCount - 12;
                    Type(query);
                    await UntilAsync(() => results.Visible && results.VirtualListSize == count);
                    Assert.All(Enumerable.Range(0, results.Items.Count),
                        index => Assert.Contains(query, results.Items[index].Text));
                    Assert.True(results.Items[0].Bounds.Bottom > 0,
                        $"First result is outside the viewport: {results.Items[0].Bounds}; top={results.TopItem?.Index}.");
                }
            });
        }
        finally { DirectorySnapshotCache.Invalidate(root.FullName); root.Delete(recursive: true); }
    }

    [Fact]
    public async Task PreviousMergeCleanup_CannotRemoveItemsFromANewFilterSession()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.FilterSession.");
        string source = Directory.CreateDirectory(Path.Combine(root.FullName, "match-source")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(root.FullName, "match-target")).FullName;
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([root.FullName]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                TextBox filter = Field<TextBox>(panel, "_filterTextBox");
                ListView results = Field<ListView>(panel, "_filterListView");
                filter.Text = "match-source";
                await UntilAsync(() => results.Visible && results.VirtualListSize == 1);
                results.Items[0].Selected = true;
                results.Items[0].Focused = true;
                results.Focus();
                RenameTestKeys.Dispatch(results, results.Handle, Keys.F2);
                TextBox editor = Field<TextBox>(panel, "_filterRenameEditor");
                Directory.Delete(source, recursive: false);
                panel.OnFileOperationFinished(new FileOperationRequest
                {
                    Kind = FileOperationKind.Move, Sources = [Path.Combine(source, "moved.txt")],
                    Destination = destination, MergeSourceDirectory = source,
                }, new FileOperationState { Status = FileOperationStatus.Completed });

                // Hold the old session's actual asynchronous cleanup continuation
                // until a new filter has finished loading, without blocking the UI.
                var gate = new DeferredContext();
                SynchronizationContext? previous = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(gate);
                try { RenameTestKeys.Dispatch(editor, editor.Handle, Keys.Escape); }
                finally { SynchronizationContext.SetSynchronizationContext(previous); }
                await gate.Posted.WaitAsync(TimeSpan.FromSeconds(10));
                results.Focus();
                RenameTestKeys.Dispatch(results, results.Handle, Keys.Escape);
                Assert.False(results.Visible);
                Directory.CreateDirectory(source);
                DirectorySnapshotCache.Invalidate(root.FullName);
                filter.Text = "match-source";
                await UntilAsync(() => results.Visible && results.VirtualListSize == 1);
                gate.Resume();
                await Task.Delay(50);
                Assert.True(results.Visible);
                Assert.Equal("match-source", filter.Text);
                Assert.Equal(1, results.VirtualListSize);
                Assert.Equal(source, results.Items[0].Tag);
            });
        }
        finally { DirectorySnapshotCache.Invalidate(root.FullName); root.Delete(recursive: true); }
    }

    private sealed class DeferredContext : SynchronizationContext
    {
        private readonly TaskCompletionSource _posted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private SendOrPostCallback? _callback;
        private object? _state;
        internal Task Posted => _posted.Task;

        public override void Post(SendOrPostCallback d, object? state)
        {
            _callback = d;
            _state = state;
            _posted.TrySetResult();
        }

        internal void Resume()
        {
            SendOrPostCallback callback = _callback ?? throw new InvalidOperationException("No cleanup continuation was posted.");
            _callback = null;
            callback(_state);
        }
    }

    private static void Type(string text)
    {
        foreach (char character in text)
        {
            IntPtr focus = NativeMethods.GetFocus();
            Assert.NotEqual(IntPtr.Zero, focus);
            NativeMethods.SendMessageI(focus, 0x0102, (IntPtr)character, (IntPtr)1);
        }
    }

    private static T Field<T>(object value, string name) where T : class =>
        (T)typeof(PanelView).GetField(name, Hidden)!.GetValue(value)!;

    private static async Task UntilAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!predicate()) await Task.Delay(20, timeout.Token);
    }
}

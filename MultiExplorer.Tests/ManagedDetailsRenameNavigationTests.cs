using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ManagedDetailsRenameNavigationTests
{
    public static IEnumerable<object[]> NavigationCases =>
        new[] { false, true }.SelectMany(direct3D => new[] { false, true }
            .SelectMany(virtualRows => new[] { false, true }
                .SelectMany(cancel => new[] { false, true }
                    .Select(change => new object[] { direct3D, virtualRows, cancel, change }))));

    [Theory]
    [MemberData(nameof(NavigationCases))]
    public async Task Tab_CommitsCurrentNameAndEditsNextThenEnterOrEscapeFinishes(
        bool direct3D, bool virtualRows, bool cancel, bool changeFirstName)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RenameTab.");
        string first = Path.Combine(folder.FullName, "a-folder");
        string firstDestination = Path.Combine(folder.FullName, "z-renamed folder");
        string second = Path.Combine(folder.FullName, "b.txt");
        string secondDestination = Path.Combine(folder.FullName, "renamed second.txt");
        Directory.CreateDirectory(first);
        await File.WriteAllTextAsync(second, "second file contents");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "c.txt"), "third file");
        if (virtualRows)
            for (int index = 0; index < 520; index++)
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, $"z-{index:D4}.txt"), "");
        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var focusSink = new TextBox { Dock = DockStyle.Bottom, TabStop = true };
                using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
                form.Controls.Add(list);
                form.Controls.Add(focusSink);
                list.SetDirect3DRendering(direct3D);
                list.ShowDirectory(folder.FullName, showHiddenItems: true);
                await UntilAsync(() => list.HasCompletedLoad(folder.FullName)
                    && (!direct3D || list.Direct3DRenderingActive));
                int initialCount = list.Items.Count;
                int editors = 0;
                int activations = 0;
                list.BeforeLabelEdit += (_, _) => editors++;
                list.ItemActivatedPath += (_, _) => activations++;
                list.RenameRequested += (_, e) => Rename(e);
                list.Items[0].Selected = true;
                list.Items[0].Focused = true;
                list.Focus();
                list.BeginRename();
                IntPtr editor = Editor(list);
                Assert.NotEqual(IntPtr.Zero, editor);
                if (changeFirstName) SetText(editor, Path.GetFileName(firstDestination));
                Press(editor, Keys.Tab);
                await UntilAsync(() => editors == 2 && Editor(list) != IntPtr.Zero
                    && list.SelectedPath == second,
                    () => DescribeState(list, editors));
                Assert.False(focusSink.Focused);
                Assert.Equal(direct3D, list.Direct3DRenderingActive);
                Assert.Equal(virtualRows, list.VirtualMode);
                Assert.Equal(initialCount, list.Items.Count);
                Assert.Equal(changeFirstName, Directory.Exists(firstDestination));
                Assert.Equal(!changeFirstName, Directory.Exists(first));
                SetText(Editor(list), Path.GetFileName(secondDestination));
                Press(Editor(list), cancel ? Keys.Escape : Keys.Enter);
                string expectedSecond = cancel ? second : secondDestination;
                await UntilAsync(() => Editor(list) == IntPtr.Zero && list.SelectedPath == expectedSecond);
                await Task.Delay(400);
                Assert.Equal(2, editors);
                Assert.Equal(0, activations);
                Assert.Equal(cancel, File.Exists(second));
                Assert.Equal(!cancel, File.Exists(secondDestination));
                Assert.Equal("second file contents", await File.ReadAllTextAsync(expectedSecond));
                Assert.True(File.Exists(Path.Combine(folder.FullName, "c.txt")));
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RepeatedTab_FollowsDisplayedOrderAndKeepsCommittedNames(bool direct3D, bool grouping)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RenameSequence.");
        string[] originals = ["a.txt", "b.txt", "c.txt"];
        string[] destinations = ["z-first.txt", "y-second.txt", "x-third.txt"];
        try
        {
            foreach (string name in originals) await File.WriteAllTextAsync(Path.Combine(folder.FullName, name), name);
            await WithListAsync(folder.FullName, async (list, _) =>
            {
                if (grouping) list.GroupBy(ManagedDetailsGroupColumn.Name);
                list.SetDirect3DRendering(direct3D);
                if (direct3D) await UntilAsync(() => list.Direct3DRenderingActive);
                int editors = 0;
                list.BeforeLabelEdit += (_, _) => editors++;
                list.BeginRename();
                for (int index = 0; index < originals.Length; index++)
                {
                    Assert.Equal(Path.Combine(folder.FullName, originals[index]), list.SelectedPath);
                    SetText(Editor(list), destinations[index]);
                    Press(Editor(list), index < 2 ? Keys.Tab : Keys.Enter);
                    if (index < 2)
                    {
                        int next = index + 1;
                        await UntilAsync(() => editors == next + 1 && Editor(list) != IntPtr.Zero
                            && list.SelectedPath == Path.Combine(folder.FullName, originals[next]),
                            () => DescribeState(list, editors));
                    }
                    else await UntilAsync(() => Editor(list) == IntPtr.Zero
                        && list.SelectedPath == Path.Combine(folder.FullName, destinations[index]));
                }
                await Task.Delay(400);
                Assert.Equal(3, editors);
                for (int index = 0; index < originals.Length; index++)
                {
                    string destination = Path.Combine(folder.FullName, destinations[index]);
                    Assert.Equal(destination, list.Items[index].Tag);
                    Assert.Equal(originals[index], await File.ReadAllTextAsync(destination));
                    Assert.False(File.Exists(Path.Combine(folder.FullName, originals[index])));
                }
            });
        }
        finally { DirectorySnapshotCache.Invalidate(folder.FullName); folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tab_OnLastItemFinishesAndOrdinaryTabStillChangesFocus(bool changeName)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RenameLast.");
        string original = Path.Combine(folder.FullName, "only.txt");
        string destination = Path.Combine(folder.FullName, "renamed.txt");
        await File.WriteAllTextAsync(original, "only item");
        try
        {
            await WithListAsync(folder.FullName, async (list, sink) =>
            {
                int editors = 0;
                list.BeforeLabelEdit += (_, _) => editors++;
                list.BeginRename();
                if (changeName) SetText(Editor(list), Path.GetFileName(destination));
                Press(Editor(list), Keys.Tab);
                string expected = changeName ? destination : original;
                await UntilAsync(() => Editor(list) == IntPtr.Zero && list.SelectedPath == expected);
                await Task.Delay(300);
                Assert.Equal(1, editors);
                Assert.True(File.Exists(expected));
                Press(list.Handle, Keys.Tab);
                await UntilAsync(() => sink.Focused);
                Assert.Equal(1, editors);
            });
        }
        finally { DirectorySnapshotCache.Invalidate(folder.FullName); folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedTab_RetriesCurrentItemBeforeAdvancing(bool emptyName)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RenameRetry.");
        string first = Path.Combine(folder.FullName, "a.txt");
        string second = Path.Combine(folder.FullName, "b.txt");
        await File.WriteAllTextAsync(first, "first contents");
        await File.WriteAllTextAsync(second, "second contents");
        try
        {
            await WithListAsync(folder.FullName, async (list, _) =>
            {
                int editors = 0;
                list.BeforeLabelEdit += (_, _) => editors++;
                list.BeginRename();
                string rejectedName = emptyName ? string.Empty : Path.GetFileName(second);
                SetText(Editor(list), rejectedName);
                Press(Editor(list), Keys.Tab);
                await UntilAsync(() => editors == 2 && Editor(list) != IntPtr.Zero && list.SelectedPath == first);
                var text = new System.Text.StringBuilder(512);
                NativeMethods.GetWindowText(Editor(list), text, text.Capacity);
                Assert.Equal(rejectedName, text.ToString());
                Assert.Equal("second contents", await File.ReadAllTextAsync(second));
                SetText(Editor(list), "fixed.txt");
                Press(Editor(list), Keys.Tab);
                await UntilAsync(() => editors == 3 && Editor(list) != IntPtr.Zero && list.SelectedPath == second);
                Press(Editor(list), Keys.Escape);
                await UntilAsync(() => Editor(list) == IntPtr.Zero);
                Assert.Equal("first contents", await File.ReadAllTextAsync(Path.Combine(folder.FullName, "fixed.txt")));
                Assert.Equal("second contents", await File.ReadAllTextAsync(second));
            }, rename =>
            {
                if (string.IsNullOrWhiteSpace(rename.NewName)) return;
                try { Rename(rename); }
                catch (IOException) { Assert.Equal("b.txt", rename.NewName); }
            });
        }
        finally { DirectorySnapshotCache.Invalidate(folder.FullName); folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(Keys.Enter)]
    [InlineData(Keys.Escape)]
    public async Task FinishKey_StopsQueuedContinuationWithoutOpeningAFile(Keys key)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RenameStop.");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "a.txt"), "first");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "b.txt"), "second");
        try
        {
            await WithListAsync(folder.FullName, async (list, _) =>
            {
                int editors = 0;
                int activations = 0;
                list.BeforeLabelEdit += (_, _) => editors++;
                list.ItemActivatedPath += (_, _) => activations++;
                list.BeginRename();
                SetText(Editor(list), "renamed.txt");
                var tab = Message.Create(Editor(list), 0x0100, (IntPtr)Keys.Tab, (IntPtr)1);
                Assert.True(list.PreProcessMessage(ref tab));
                var stop = Message.Create(list.Handle, 0x0100, (IntPtr)key, (IntPtr)1);
                Assert.True(list.PreProcessMessage(ref stop));
                await UntilAsync(() => Editor(list) == IntPtr.Zero
                    && list.SelectedPath == Path.Combine(folder.FullName, "renamed.txt"));
                await Task.Delay(300);
                Assert.Equal(1, editors);
                Assert.Equal(0, activations);
            });
        }
        finally { DirectorySnapshotCache.Invalidate(folder.FullName); folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task Continuation_DoesNotStealFocusWhenTheUserLeavesTheList()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RenameFocus.");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "a.txt"), "first");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "b.txt"), "second");
        try
        {
            await WithListAsync(folder.FullName, async (list, sink) =>
            {
                int editors = 0;
                list.BeforeLabelEdit += (_, _) => editors++;
                list.BeginRename();
                SetText(Editor(list), "renamed.txt");
                var tab = Message.Create(Editor(list), 0x0100, (IntPtr)Keys.Tab, (IntPtr)1);
                Assert.True(list.PreProcessMessage(ref tab));
                sink.Focus();
                await UntilAsync(() => list.SelectedPath == Path.Combine(folder.FullName, "renamed.txt"));
                await Task.Delay(300);
                Assert.True(sink.Focused);
                Assert.Equal(IntPtr.Zero, Editor(list));
                Assert.Equal(1, editors);
            });
        }
        finally { DirectorySnapshotCache.Invalidate(folder.FullName); folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task Tab_HandlesUnchangedNamesAndHiddenExtensions()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RenameExtension.");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "a.txt"), "first");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "b.txt"), "second");
        try
        {
            await WithListAsync(folder.FullName, async (list, _) =>
            {
                list.ApplyShellDisplaySettings(false, false, false, true);
                await UntilAsync(() => list.HasCompletedLoad(folder.FullName));
                int editors = 0;
                list.BeforeLabelEdit += (_, _) => editors++;
                list.BeginRename();
                Press(Editor(list), Keys.Tab);
                await UntilAsync(() => editors == 2 && Editor(list) != IntPtr.Zero
                    && list.SelectedPath == Path.Combine(folder.FullName, "b.txt"));
                var text = new System.Text.StringBuilder(512);
                NativeMethods.GetWindowText(Editor(list), text, text.Capacity);
                Assert.Equal("b", text.ToString());
                SetText(Editor(list), "renamed");
                Press(Editor(list), Keys.Enter);
                await UntilAsync(() => Editor(list) == IntPtr.Zero
                    && list.SelectedPath == Path.Combine(folder.FullName, "renamed.txt"));
                Assert.True(File.Exists(Path.Combine(folder.FullName, "a.txt")));
                Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(folder.FullName, "renamed.txt")));
            });
        }
        finally { DirectorySnapshotCache.Invalidate(folder.FullName); folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(Keys.Delete)]
    [InlineData(Keys.Back)]
    [InlineData(Keys.Space)]
    public async Task EditingKeys_BetweenRowsDoNotTriggerFileCommands(Keys key)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RenamePendingKeys.");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "a.txt"), "first");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "b.txt"), "second");
        try
        {
            await WithListAsync(folder.FullName, async (list, _) =>
            {
                int editors = 0;
                int commands = 0;
                list.BeforeLabelEdit += (_, _) => editors++;
                list.CommandRequested += (_, _) => commands++;
                list.QuickLookRequested += (_, _) => commands++;
                list.BeginRename();
                SetText(Editor(list), "renamed.txt");
                var tab = Message.Create(Editor(list), 0x0100, (IntPtr)Keys.Tab, (IntPtr)1);
                Assert.True(list.PreProcessMessage(ref tab));
                Assert.True(MainForm.IsHistoryTextInput(list.Handle));
                var editKey = Message.Create(list.Handle, 0x0100, (IntPtr)key, (IntPtr)1);
                Assert.True(list.PreProcessMessage(ref editKey));
                await UntilAsync(() => editors == 2 && Editor(list) != IntPtr.Zero
                    && list.SelectedPath == Path.Combine(folder.FullName, "b.txt"));
                Assert.Equal(0, commands);
                Press(Editor(list), Keys.Escape);
                await UntilAsync(() => Editor(list) == IntPtr.Zero);
                Assert.True(File.Exists(Path.Combine(folder.FullName, "b.txt")));
            });
        }
        finally { DirectorySnapshotCache.Invalidate(folder.FullName); folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ShiftTab_CommitsAndRenamesPreviousItem(bool direct3D, bool cancel)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RenamePrevious.");
        string previous = Path.Combine(folder.FullName, "a-folder");
        string current = Path.Combine(folder.FullName, "b.txt");
        Directory.CreateDirectory(previous);
        await File.WriteAllTextAsync(current, "current");
        try
        {
            await WithListAsync(folder.FullName, async (list, _) =>
            {
                list.SetDirect3DRendering(direct3D);
                if (direct3D) await UntilAsync(() => list.Direct3DRenderingActive);
                list.SelectedIndices.Clear();
                list.Items[1].Selected = true;
                list.Items[1].Focused = true;
                list.BeginRename();
                SetText(Editor(list), "renamed.txt");
                RenameTestKeys.Dispatch(list, Editor(list), Keys.Tab, Keys.Shift);
                await UntilAsync(() => Editor(list) != IntPtr.Zero && list.SelectedPath == previous);
                Assert.True(File.Exists(Path.Combine(folder.FullName, "renamed.txt")));
                SetText(Editor(list), "renamed-folder");
                Press(Editor(list), cancel ? Keys.Escape : Keys.Enter);
                await UntilAsync(() => Editor(list) == IntPtr.Zero);
                Assert.Equal(cancel, Directory.Exists(previous));
                Assert.Equal(!cancel, Directory.Exists(Path.Combine(folder.FullName, "renamed-folder")));
            });
        }
        finally { DirectorySnapshotCache.Invalidate(folder.FullName); folder.Delete(recursive: true); }
    }

    private static async Task WithListAsync(string path,
        Func<ManagedDetailsListView, TextBox, Task> action, Action<ManagedRenameEventArgs>? rename = null)
    {
        await RunOnStaFormAsync(async form =>
        {
            using var sink = new TextBox { Dock = DockStyle.Bottom, TabStop = true, TabIndex = 1 };
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill, TabIndex = 0 };
            form.Controls.Add(list);
            form.Controls.Add(sink);
            list.ShowDirectory(path, showHiddenItems: true);
            await UntilAsync(() => list.HasCompletedLoad(path));
            list.RenameRequested += (_, e) => (rename ?? Rename)(e);
            list.Items[0].Selected = true;
            list.Items[0].Focused = true;
            list.Focus();
            await action(list, sink);
        });
    }

    private static void Rename(ManagedRenameEventArgs rename)
    {
        if (Path.GetFileName(rename.Path) == rename.NewName) return;
        string destination = Path.Combine(Path.GetDirectoryName(rename.Path)!, rename.NewName);
        if (Directory.Exists(rename.Path)) Directory.Move(rename.Path, destination);
        else File.Move(rename.Path, destination);
        rename.RenamedPath = destination;
    }

    private static IntPtr Editor(ManagedDetailsListView list) => NativeMethods.SendMessageI(
        list.Handle, NativeMethods.LVM_GETEDITCONTROL, IntPtr.Zero, IntPtr.Zero);

    private static void SetText(IntPtr editor, string text)
    {
        Assert.NotEqual(IntPtr.Zero, editor);
        IntPtr buffer = Marshal.StringToHGlobalUni(text);
        try { NativeMethods.SendMessageI(editor, 0x000C /* WM_SETTEXT */, IntPtr.Zero, buffer); }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static void Press(IntPtr window, Keys key)
    {
        Control owner = Control.FromChildHandle(window)
            ?? throw new InvalidOperationException("The rename window has no managed owner.");
        RenameTestKeys.Dispatch(owner, window, key);
    }

    private static string DescribeState(ManagedDetailsListView list, int editors) =>
        $"Editors={editors}, Editor={Editor(list)}, Selection={list.SelectedPath}, "
        + $"Focused={list.ContainsFocus}, Pending={list.IsRenameContinuationPending}, "
        + $"NativeFocus={NativeMethods.GetFocus()}, Count={list.Items.Count}";

    private static async Task UntilAsync(Func<bool> condition, Func<string>? state = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { while (!condition()) await Task.Delay(20, timeout.Token); }
        catch (OperationCanceledException ex)
        {
            throw new TimeoutException(state?.Invoke() ?? "The rename condition was not reached.", ex);
        }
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
                    ClientSize = new Size(900, 450),
                    AutoScaleDimensions = new SizeF(96, 96),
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

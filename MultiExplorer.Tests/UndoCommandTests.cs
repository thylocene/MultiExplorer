using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class UndoCommandTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NativeHistory_UsesCanonicalVerbAndCurrentAvailability(bool available, bool redo)
    {
        await RunStaAsync(() =>
        {
            ShellHistoryAction action = redo ? ShellHistoryAction.Redo : ShellHistoryAction.Undo;
            var menu = new UndoMenu(available, "&Copie annulée\tCtrl+Z") { Verb = action.ToString() };
            var query = ShellHistoryCommand.ReadCommands(menu, IntPtr.Zero, execute: null);
            Assert.Equal(new ShellHistoryCommandState(available, "Copie annulée"), query.State.GetCommand(action));
            Assert.False(query.Invoked);
            Assert.Equal(0, menu.Invocations);

            var execute = ShellHistoryCommand.ReadCommands(menu, (IntPtr)123, execute: action);
            Assert.Equal(available, execute.Invoked);
            Assert.Equal(available ? 1 : 0, menu.Invocations);
            if (available)
            {
                Assert.Equal((IntPtr)123, menu.LastInvocation.hwnd);
                Assert.Equal((IntPtr)3, menu.LastInvocation.lpVerb);
                Assert.Equal((IntPtr)3, menu.LastInvocation.lpVerbW);
            }
        });
    }

    [Fact]
    public async Task NativeUndo_DoesNotInvokeAnUnrelatedOrNowDisabledCommand()
    {
        await RunStaAsync(() =>
        {
            var menu = new UndoMenu(true, "Undo Copy");
            Assert.True(ShellHistoryCommand.ReadCommands(menu, IntPtr.Zero).State.Undo.Available);
            menu.Available = false;
            Assert.False(ShellHistoryCommand.ReadCommands(menu, IntPtr.Zero, ShellHistoryAction.Undo).Invoked);
            menu.Available = true;
            menu.Verb = "delete";
            Assert.False(ShellHistoryCommand.ReadCommands(menu, IntPtr.Zero, ShellHistoryAction.Undo).Invoked);
            Assert.Equal(0, menu.Invocations);
        });
    }

    [Fact]
    public async Task NativeUndo_PropagatesWindowsFailures()
    {
        await RunStaAsync(() =>
        {
            var menu = new UndoMenu(true, "Undo Copy") { Result = unchecked((int)0x80070005) };
            Assert.Throws<UnauthorizedAccessException>(() =>
                ShellHistoryCommand.ReadCommands(menu, IntPtr.Zero, ShellHistoryAction.Undo));
            Assert.Equal(1, menu.Invocations);
        });
    }

    [Theory]
    [InlineData((int)FileOperationKind.Copy, true)]
    [InlineData((int)FileOperationKind.Move, true)]
    [InlineData((int)FileOperationKind.Delete, true)]
    [InlineData((int)FileOperationKind.DeletePermanently, false)]
    public void UserOperations_RecordUndoExceptPermanentDeletion(int kind, bool expected)
    {
        uint flags = ShellFileOperationOptions.CreateFlags((FileOperationKind)kind, false);
        Assert.Equal(expected, (flags & 0x20000000) != 0);
        Assert.Equal(expected, (flags & 0x40) != 0);
    }

    [Fact]
    public async Task UndoIconAndMenus_ReflectAvailabilityAndIssueUndo()
    {
        await RunStaAsync(() =>
        {
            using var bar = new CommandBar { Width = 598 };
            using var band = new ExplorerCommandBand();
            var button = bar.Items.OfType<ToolStripButton>()
                .Single(item => item.ToolTipText == "Undo (Ctrl+Z)");
            Assert.NotNull(button.Image);
            bar.CreateControl();
            bar.PerformLayout();
            Assert.Equal(ToolStripItemPlacement.Main, button.Placement);
            var state = new PaneCommandState(false, false, false, false,
                ShellSelectionSnapshot.Empty, false);
            bar.UpdateCommandState(state);
            band.UpdateCommandState(state);
            Assert.False(button.Enabled);
            CommandBar.Cmd? issued = null;
            bar.CommandIssued += (_, command) => issued = command;
            button.PerformClick();
            Assert.Null(issued);

            var history = new ShellHistoryState(new(true, "Undo Copy"), new(false, "Redo"));
            bar.SetHistoryText(history);
            band.SetHistoryText(history);
            bar.UpdateCommandState(state with { UndoAvailable = true });
            band.UpdateCommandState(state with { UndoAvailable = true });
            Assert.True(button.Enabled); // Independent of selection/location.
            Assert.Equal("Undo Copy (Ctrl+Z)", button.ToolTipText);
            Assert.Equal(button.ToolTipText, button.AccessibleName);
            button.PerformClick();
            Assert.Equal(CommandBar.Cmd.Undo, issued);
            var organize = band.Items.OfType<ToolStripDropDownButton>().Single();
            Assert.True(organize.DropDownItems.OfType<ToolStripMenuItem>()
                .Single(item => item.Text == "Undo Copy").Enabled);
        });
    }

    [Fact]
    public async Task CtrlZ_PreservesTextEditingUndo()
    {
        Assert.Equal(CommandBar.Cmd.Undo, MainForm.GetApplicationShortcut(0x100, (IntPtr)Keys.Z, Keys.Control));
        Assert.Null(MainForm.GetApplicationShortcut(0x100, (IntPtr)Keys.Z, Keys.Control | Keys.Shift));
        await RunStaAsync(() =>
        {
            using var text = new TextBox();
            using var rich = new RichTextBox();
            using var list = new ListView();
            Assert.True(MainForm.IsHistoryTextInput(text.Handle));
            Assert.True(MainForm.IsHistoryTextInput(rich.Handle));
            Assert.False(MainForm.IsHistoryTextInput(list.Handle));
        });
    }

    [Fact]
    public async Task NativeRedo_RequeriesBothActionsAndNeverFallsBackToUndo()
    {
        await RunStaAsync(() =>
        {
            var menu = new HistoryMenu();
            var state = ShellHistoryCommand.ReadCommands(menu, IntPtr.Zero).State;
            Assert.True(state.Undo.Available);
            Assert.True(state.Redo.Available);
            Assert.Equal("Redo Copy", state.Redo.Text);
            Assert.Equal(1, menu.Queries); // One snapshot supplies both buttons.

            // Menu offsets can change between polling and clicking.
            menu.RedoOffset = 11;
            Assert.True(ShellHistoryCommand.ReadCommands(menu, (IntPtr)123, ShellHistoryAction.Redo).Invoked);
            Assert.Equal((IntPtr)11, menu.LastVerb);
            menu.RedoAvailable = false;
            Assert.False(ShellHistoryCommand.ReadCommands(menu, IntPtr.Zero, ShellHistoryAction.Redo).Invoked);
            menu.IncludeRedo = false;
            var missing = ShellHistoryCommand.ReadCommands(menu, IntPtr.Zero, ShellHistoryAction.Redo);
            Assert.False(missing.Invoked);
            Assert.False(missing.State.Redo.Available);
            Assert.True(missing.State.Undo.Available);
            Assert.Equal(1, menu.Invocations);
        });
    }

    [Fact]
    public async Task RedoIcon_IsNextToUndoAndMenusFollowAvailability()
    {
        await RunStaAsync(() =>
        {
            using var bar = new CommandBar { Width = 598 };
            using var band = new ExplorerCommandBand();
            var undo = bar.Items.OfType<ToolStripButton>().Single(item => item.ToolTipText == "Undo (Ctrl+Z)");
            var redo = bar.Items.OfType<ToolStripButton>().Single(item => item.ToolTipText == "Redo (Ctrl+Y)");
            Assert.Equal(bar.Items.IndexOf(undo) + 1, bar.Items.IndexOf(redo));
            Assert.NotNull(redo.Image);
            bar.CreateControl();
            bar.PerformLayout();
            Assert.Equal(ToolStripItemPlacement.Main, undo.Placement);
            Assert.Equal(ToolStripItemPlacement.Main, redo.Placement);
            Assert.True(redo.Bounds.Left >= undo.Bounds.Right);

            var state = new PaneCommandState(false, false, false, false, ShellSelectionSnapshot.Empty, false);
            CommandBar.Cmd? issued = null;
            bar.CommandIssued += (_, command) => issued = command;
            bar.UpdateCommandState(state);
            redo.PerformClick();
            Assert.False(redo.Enabled);
            Assert.Null(issued);
            var history = new ShellHistoryState(new(false, "Undo"), new(true, "Redo Copy"));
            bar.SetHistoryText(history);
            band.SetHistoryText(history);
            state = state with { RedoAvailable = true };
            bar.UpdateCommandState(state);
            band.UpdateCommandState(state);
            Assert.False(undo.Enabled);
            Assert.True(redo.Enabled);
            Assert.Equal("Redo Copy (Ctrl+Y)", redo.ToolTipText);
            Assert.Equal(redo.ToolTipText, redo.AccessibleName);
            redo.PerformClick();
            Assert.Equal(CommandBar.Cmd.Redo, issued);

            var organize = band.Items.OfType<ToolStripDropDownButton>().Single();
            var menu = organize.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text == "Redo Copy");
            Assert.Equal("Ctrl+Y", menu.ShortcutKeyDisplayString);
            band.CommandIssued += (_, command) => issued = command;
            issued = null;
            menu.PerformClick();
            Assert.Equal(CommandBar.Cmd.Redo, issued);
            band.UpdateCommandState(state with { RedoAvailable = false });
            Assert.False(menu.Enabled);
        });
    }

    [Fact]
    public async Task Pane_RoutesOnlyAvailableHistoryCommands()
    {
        await RunStaAsync(() =>
        {
            using var pane = new PanelView();
            var issued = new List<ShellHistoryAction>();
            pane.HistoryRequested += (_, action) => issued.Add(action);
            pane.ExecuteCommand(CommandBar.Cmd.Redo);
            Assert.Empty(issued);
            pane.SetHistoryState(new(new(false, "Undo"), new(true, "Redo Copy")));
            pane.ExecuteCommand(CommandBar.Cmd.Undo);
            pane.ExecuteCommand(CommandBar.Cmd.Redo);
            Assert.Equal([ShellHistoryAction.Redo], issued);
            pane.SetHistoryState(ShellHistoryState.Unavailable);
            pane.ExecuteCommand(CommandBar.Cmd.Redo);
            Assert.Single(issued);
        });
    }

    [Theory]
    [InlineData(Keys.Control, true)]
    [InlineData(Keys.Control | Keys.Shift, false)]
    [InlineData(Keys.Control | Keys.Alt, false)]
    [InlineData(Keys.None, false)]
    public void RedoShortcut_RequiresCtrlY(Keys modifiers, bool matches)
    {
        Assert.Equal(matches ? CommandBar.Cmd.Redo : (CommandBar.Cmd?)null,
            MainForm.GetApplicationShortcut(0x100, (IntPtr)Keys.Y, modifiers));
        Assert.Null(MainForm.GetApplicationShortcut(0x101, (IntPtr)Keys.Y, modifiers));
    }

    private sealed class HistoryMenu : NativeMethods.IContextMenu
    {
        internal bool RedoAvailable { get; set; } = true;
        internal bool IncludeRedo { get; set; } = true;
        internal uint RedoOffset { get; set; } = 7;
        internal int Queries { get; private set; }
        internal int Invocations { get; private set; }
        internal IntPtr LastVerb { get; private set; }

        public int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags)
        {
            Queries++;
            NativeMethods.AppendMenu(menu, 0, first + 2, "&Undo Move\tCtrl+Z");
            if (IncludeRedo)
                NativeMethods.AppendMenu(menu, RedoAvailable ? 0u : 3u, first + RedoOffset, "&Redo Copy\tCtrl+Y");
            return (int)RedoOffset + 1;
        }

        public int GetCommandString(UIntPtr id, uint type, IntPtr reserved, IntPtr name, uint capacity)
        {
            char[] value = (id.ToUInt32() == 2 ? "undo\0" : "redo\0").ToCharArray();
            Marshal.Copy(value, 0, name, value.Length);
            return 0;
        }

        public int InvokeCommand(ref NativeMethods.CMINVOKECOMMANDINFO invocation)
        {
            Invocations++;
            LastVerb = invocation.lpVerb;
            return 0;
        }
    }

    private sealed class UndoMenu(bool available, string text) : NativeMethods.IContextMenu
    {
        internal bool Available { get; set; } = available;
        internal string Verb { get; set; } = "undo";
        internal int Result { get; init; }
        internal int Invocations { get; private set; }
        internal NativeMethods.CMINVOKECOMMANDINFO LastInvocation { get; private set; }

        public int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags)
        {
            NativeMethods.AppendMenu(menu, 0x800, 0, string.Empty); // Separator is never queried for a verb.
            NativeMethods.AppendMenu(menu, Available ? 0u : 3u, first + 3, text);
            return 4;
        }

        public int GetCommandString(UIntPtr id, uint type, IntPtr reserved, IntPtr name, uint capacity)
        {
            Assert.Equal(3u, id.ToUInt32());
            char[] chars = (Verb + '\0').ToCharArray();
            Marshal.Copy(chars, 0, name, chars.Length);
            return 0;
        }

        public int InvokeCommand(ref NativeMethods.CMINVOKECOMMANDINFO invocation)
        {
            Invocations++;
            LastInvocation = invocation;
            return Result;
        }
    }

    private static Task RunStaAsync(Action action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completed.SetResult(); }
            catch (Exception ex) { completed.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}

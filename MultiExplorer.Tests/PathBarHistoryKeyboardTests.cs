using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class PathBarHistoryKeyboardTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly string[] History = Enumerable.Range(0, 15)
        .Select(index => $@"C:\History\Folder {index:D2}").ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArrowsSelectAndScrollHistoryWhileEditorKeepsFocus(bool firstUp)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var bar = CreateBar(owner);
            bar.EditAddress();
            await UntilAsync(() => Popup(bar)?.Visible == true);
            TextBox editor = Editor(bar);
            ListBox list = List(bar);
            var destinations = new List<string>();
            bar.Navigate += (_, path) => destinations.Add(path);
            SendKey(editor, firstUp ? Keys.Up : Keys.Down);
            Assert.Equal(firstUp ? 14 : 0, list.SelectedIndex);
            Assert.Equal(History[list.SelectedIndex], editor.Text);
            Assert.True(editor.Focused);
            for (int index = 0; index < 20; index++) SendKey(editor, Keys.Down);
            Assert.Equal(14, list.SelectedIndex);
            Assert.True(list.TopIndex > 0);
            Assert.Equal(History[14], editor.Text);
            SendKey(editor, Keys.Up);
            Assert.Equal(13, list.SelectedIndex);
            Assert.Equal(History[13], editor.Text);
            Assert.Empty(destinations);
            Assert.Equal(History, bar.GetHistory());
            SendKey(editor, Keys.Enter);
            Assert.Equal([History[13]], destinations);
            Assert.False(Field<bool>(bar, "_editing"));
        });
    }

    [Fact]
    public async Task ImmediateArrowSelectionSurvivesDeferredPopupOpening()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var bar = CreateBar(owner);
            bar.EditAddress();
            SendKey(Editor(bar), Keys.Down);
            SendKey(Editor(bar), Keys.Down);
            Form popup = Popup(bar)!;
            await Task.Delay(20);
            Assert.Same(popup, Popup(bar));
            Assert.Equal(1, List(bar).SelectedIndex);
            Assert.Equal(History[1], Editor(bar).Text);
            SendKey(Editor(bar), Keys.Escape);
        });
    }

    [Fact]
    public async Task EditingSelectedPathClearsHighlightAndEnterUsesTheEditedAddress()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var bar = CreateBar(owner);
            bar.EditAddress();
            await UntilAsync(() => Popup(bar)?.Visible == true);
            var destinations = new List<string>();
            bar.Navigate += (_, path) => destinations.Add(path);
            TextBox editor = Editor(bar);
            SendKey(editor, Keys.Down);
            SendKey(editor, Keys.Down);
            editor.SelectedText = @"%TEMP%\Edited folder";
            Assert.Equal(-1, List(bar).SelectedIndex);
            SendKey(editor, Keys.Enter);
            Assert.Equal([Environment.ExpandEnvironmentVariables(@"%TEMP%\Edited folder")], destinations);
        });
    }

    [Fact]
    public async Task EnterExpandsTildeToTheUserHomeDirectory()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var bar = CreateBar(owner);
            bar.EditAddress();
            await UntilAsync(() => Popup(bar)?.Visible == true);
            var destinations = new List<string>();
            bar.Navigate += (_, path) => destinations.Add(path);
            Editor(bar).Text = @"~\Documents";
            SendKey(Editor(bar), Keys.Enter);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Assert.Equal([Path.Combine(home, "Documents")], destinations);
        });
    }

    [Fact]
    public async Task EscapeCancelsPreviewWithoutChangingTheCurrentPathOrHistory()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var bar = CreateBar(owner);
            bar.EditAddress();
            await UntilAsync(() => Popup(bar)?.Visible == true);
            var destinations = new List<string>();
            bar.Navigate += (_, path) => destinations.Add(path);
            SendKey(Editor(bar), Keys.Up);
            Assert.Equal(History[^1], Editor(bar).Text);
            SendKey(Editor(bar), Keys.Escape);
            Assert.Empty(destinations);
            Assert.False(Field<bool>(bar, "_editing"));
            Assert.Null(Popup(bar));
            Assert.Equal(History[0], bar.AccessibleDescription);
            Assert.Equal(History, bar.GetHistory());
        });
    }

    [Fact]
    public async Task MouseChoiceStillCommitsAfterKeyboardSelection()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var bar = CreateBar(owner);
            bar.EditAddress();
            await UntilAsync(() => Popup(bar)?.Visible == true);
            var destinations = new List<string>();
            bar.Navigate += (_, path) => destinations.Add(path);
            SendKey(Editor(bar), Keys.Down);
            ListBox list = List(bar);
            Rectangle row = list.GetItemRectangle(3);
            typeof(ListBox).GetMethod("OnMouseDown", Hidden)!.Invoke(list,
                [new MouseEventArgs(MouseButtons.Left, 1, row.Left + 8, row.Top + row.Height / 2, 0)]);
            Assert.Equal([History[3]], destinations);
            Assert.False(Field<bool>(bar, "_editing"));
        });
    }

    [Fact]
    public async Task EmptyHistoryLeavesTypedTextAndFocusIntact()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            using var bar = new PathBar();
            owner.Controls.Add(bar);
            bar.EditAddress();
            Editor(bar).Text = "typed text";
            SendKey(Editor(bar), Keys.Up);
            SendKey(Editor(bar), Keys.Down);
            Assert.Equal("typed text", Editor(bar).Text);
            Assert.True(Editor(bar).Focused);
            Assert.Null(Popup(bar));
            SendKey(Editor(bar), Keys.Escape);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ReopeningWithAnArrowIgnoresTheOldPopupCloseCallback()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var bar = CreateBar(owner);
            bar.EditAddress();
            await UntilAsync(() => Popup(bar)?.Visible == true);
            Form oldPopup = Popup(bar)!;
            oldPopup.Close();
            SendKey(Editor(bar), Keys.Down);
            await Task.Delay(20);
            Assert.True(Field<bool>(bar, "_editing"));
            Assert.NotSame(oldPopup, Popup(bar));
            Assert.Equal(0, List(bar).SelectedIndex);
            SendKey(Editor(bar), Keys.Escape);
        });
    }

    private static PathBar CreateBar(Form owner)
    {
        var bar = new PathBar { Width = 700 };
        owner.Controls.Add(bar);
        bar.SetPath(History[0]);
        bar.SetHistory(History);
        return bar;
    }

    // Use the same preprocessing and key-message route as the WinForms message
    // loop, so the test catches dialog-navigation keys that never reach KeyDown.
    private static void SendKey(TextBox editor, Keys key)
    {
        byte[] original = new byte[256];
        Assert.True(NativeMethods.GetKeyboardState(original));
        try
        {
            // Synthetic unmodified keys must not inherit the user's current
            // modifier state. This changes only this test thread's key state.
            Assert.True(NativeMethods.SetKeyboardState(new byte[256]));
            var message = Message.Create(editor.Handle, 0x0100, (IntPtr)key, (IntPtr)1);
            if (editor.PreProcessControlMessage(ref message) != PreProcessControlState.MessageProcessed)
                NativeMethods.SendMessageI(editor.Handle, (uint)message.Msg, message.WParam, message.LParam);
        }
        finally { NativeMethods.SetKeyboardState(original); }
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
    private static Form? Popup(PathBar bar) => Field<Form?>(bar, "_historyPopup");
    private static ListBox List(PathBar bar) => Popup(bar)!.Controls.OfType<ListBox>().Single();
    private static TextBox Editor(PathBar bar) => Field<TextBox>(bar, "_editor");
    private static T Field<T>(PathBar bar, string name) => (T)typeof(PathBar).GetField(name, Hidden)!.GetValue(bar)!;
}

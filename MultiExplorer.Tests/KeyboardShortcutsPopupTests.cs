using System.Reflection;
using System.Diagnostics;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class KeyboardShortcutsPopupTests(ITestOutputHelper output)
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task PopupOpeningCost_RecordsConstructionAndFirstPaint()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var preparation = Stopwatch.StartNew();
            using var popup = new KeyboardShortcutsForm();
            IntPtr previousForeground = NativeMethods.GetForegroundWindow();
            popup.PrepareForDisplay(owner);
            Assert.False(popup.Visible);
            Assert.Equal(previousForeground, NativeMethods.GetForegroundWindow());
            output.WriteLine($"One-time preparation: {preparation.ElapsedMilliseconds} ms.");
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var elapsed = Stopwatch.StartNew();
                var painted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Control table = popup.Controls.Find("dgvShortcuts", true).Single();
                PaintEventHandler onPaint = (_, _) => painted.TrySetResult();
                table.Paint += onPaint;
                popup.Show(owner);
                await painted.Task.WaitAsync(TimeSpan.FromSeconds(3));
                table.Paint -= onPaint;
                output.WriteLine($"Open {attempt + 1}: first table paint {elapsed.ElapsedMilliseconds} ms.");
                Assert.True(elapsed.ElapsedMilliseconds < 100, $"Prepared popup took {elapsed.ElapsedMilliseconds} ms to paint.");
                popup.Close();
                Assert.False(popup.Visible);
                Assert.False(popup.IsDisposed);
            }
        });
    }

    [Theory]
    [InlineData(0x0100, Keys.Control | Keys.Shift, true)]
    [InlineData(0x0100, Keys.Control, false)]
    [InlineData(0x0100, Keys.Shift, false)]
    [InlineData(0x0100, Keys.None, false)]
    [InlineData(0x0100, Keys.Control | Keys.Shift | Keys.Alt, false)]
    [InlineData(0x0101, Keys.Control | Keys.Shift, false)]
    public void OnlyCtrlShiftKKeyDownOpensShortcuts(int message, Keys modifiers, bool expected)
    {
        Assert.Equal(expected ? CommandBar.Cmd.KeyboardShortcuts : (CommandBar.Cmd?)null,
            MainForm.GetApplicationShortcut(message, (IntPtr)Keys.K, modifiers));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PopupSearchesHelpRowsAndEscapeClosesFromEitherControl(bool focusGrid)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var popup = new KeyboardShortcutsForm();
            popup.Show(owner);
            var search = (TextBox)popup.Controls.Find("txtFilter", true).Single();
            var grid = (DataGridView)popup.Controls.Find("dgvShortcuts", true).Single();
            Assert.Equal(KeyboardShortcutCatalog.Entries.Count, grid.RowCount);
            Assert.True(owner.Enabled);
            search.Text = "ctrl+shift+k";
            Assert.Equal(1, grid.RowCount);
            var entry = Assert.IsType<KeyboardShortcut>(grid.Rows[0].DataBoundItem);
            Assert.Equal("Ctrl + Shift + K", entry.Shortcut);
            search.Text = "definitely no matching shortcut";
            Assert.Equal(0, grid.RowCount);
            Assert.Contains("No matching shortcuts", popup.Controls.Find("lblHint", true).Single().Text);
            search.Text = string.Empty;
            Assert.Equal(KeyboardShortcutCatalog.Entries.Count, grid.RowCount);
            Control focused = focusGrid ? grid : search;
            Assert.True(focused.Focus());
            Assert.True(NativeMethods.PostMessage(focused.Handle, 0x0100, (IntPtr)Keys.Escape, IntPtr.Zero));
            await UntilAsync(() => !popup.Visible);
            Assert.False(popup.IsDisposed);
            Assert.True(owner.Visible);
        });
    }

    [Theory]
    [InlineData(1F, ApplicationTheme.Light)]
    [InlineData(1.5F, ApplicationTheme.Light)]
    [InlineData(2F, ApplicationTheme.Light)]
    [InlineData(2.5F, ApplicationTheme.Light)]
    [InlineData(1F, ApplicationTheme.Dark)]
    [InlineData(1.5F, ApplicationTheme.Dark)]
    [InlineData(2F, ApplicationTheme.Dark)]
    [InlineData(2.5F, ApplicationTheme.Dark)]
    public async Task PopupKeepsControlsAndWrappedRowsReadable(float scale, ApplicationTheme theme)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            ThemeManager.SetCurrent(theme);
            try
            {
                using var popup = new KeyboardShortcutsForm();
                popup.Show(owner);
                using var font = new Font(popup.Font.FontFamily, popup.Font.SizeInPoints * scale);
                popup.Scale(new SizeF(scale, scale));
                popup.Font = font;
                typeof(KeyboardShortcutsForm).GetMethod("FitWorkingArea", Instance)!.Invoke(popup, null);
                popup.PerformLayout();
                var grid = (DataGridView)popup.Controls.Find("dgvShortcuts", true).Single();
                grid.AutoResizeRows();
                var close = (RoundedButton)popup.Controls.Find("btnClose", true).Single();
                var filter = (TextBox)popup.Controls.Find("txtFilter", true).Single();
                Assert.True(Screen.FromControl(popup).WorkingArea.Contains(popup.Bounds));
                Assert.True(close.Parent!.ClientRectangle.Contains(close.Bounds));
                Assert.True(filter.Parent!.ClientRectangle.Contains(filter.Bounds));
                Assert.True(grid.Parent!.ClientRectangle.Contains(grid.Bounds));
                Assert.True(close.Width >= TextRenderer.MeasureText(close.Text, close.Font).Width + close.Padding.Horizontal);
                Assert.True(close.Height >= TextRenderer.MeasureText(close.Text, close.Font).Height + close.Padding.Vertical);
                foreach (DataGridViewRow row in grid.Rows)
                    Assert.True(row.Height >= row.GetPreferredHeight(row.Index, DataGridViewAutoSizeRowMode.AllCells, true));
                string? diagnostics = Environment.GetEnvironmentVariable("MULTIEXPLORER_SHORTCUTS_DIAGNOSTICS");
                if (diagnostics is not null)
                {
                    Directory.CreateDirectory(diagnostics);
                    using var bitmap = new Bitmap(popup.Width, popup.Height);
                    popup.DrawToBitmap(bitmap, popup.ClientRectangle with { Size = popup.Size });
                    bitmap.Save(Path.Combine(diagnostics, $"shortcuts-{theme}-{scale:0.0}.png"));
                }
                popup.Close();
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ShortcutOpensOneNonmodalPopupFromManagedAndNativeViews()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.ShortcutsPopup.");
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root.FullName, "operations"));
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                using var main = new MainForm(new AppSettings
                {
                    FileViewer = "Disabled", LeftPanelPath = root.FullName, RightPanelPath = root.FullName,
                    LeftPanelTabs = [root.FullName], RightPanelTabs = [root.FullName], MinimizeToTray = false,
                    UseDirect3DRendering = false, ShowWindowVk = (int)Keys.F23,
                    ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                }, false, null, synchronizeStartupRegistration: static () => Task.CompletedTask, saveSettings: static _ => { });
                main.StartPosition = FormStartPosition.Manual;
                main.Location = new Point(-30000, -30000);
                PanelView left = Field<PanelView>(main, "_leftPanel")!;
                PanelView right = Field<PanelView>(main, "_rightPanel")!;
                try
                {
                    main.Show(owner);
                    await UntilAsync(() => Field<bool>(main, "_explorerPanelsLaunched") && !left.IsInitialLoading && !right.IsInitialLoading);
                    await UntilAsync(() => Field<KeyboardShortcutsForm>(main, "_keyboardShortcutsForm") is not null);
                    var prepared = Field<KeyboardShortcutsForm>(main, "_keyboardShortcutsForm")!;
                    Assert.True(prepared.IsHandleCreated);
                    Assert.False(prepared.Visible);
                    var managed = Field<ManagedDetailsListView>(left, "_managedDetailsListView")!;
                    SendShortcut(main, managed.Handle);
                    var first = Field<KeyboardShortcutsForm>(main, "_keyboardShortcutsForm")!;
                    Assert.NotNull(first);
                    Assert.Same(prepared, first);
                    Assert.Same(main, first.Owner);
                    Assert.True(main.Enabled);
                    SendShortcut(main, managed.Handle);
                    Assert.Same(first, Field<KeyboardShortcutsForm>(main, "_keyboardShortcutsForm"));
                    await Task.Delay(50);
                    SendShortcut(main, first.Controls.Find("txtFilter", true).Single().Handle, handled: false);
                    first.Close();
                    Assert.Same(first, Field<KeyboardShortcutsForm>(main, "_keyboardShortcutsForm"));
                    Assert.False(first.Visible);

                    right.ExecuteCommand(CommandBar.Cmd.ViewIcons);
                    ExplorerHost host = right.ActiveHost!;
                    await UntilAsync(() => host.TryGetFileViewBounds(out _));
                    BrowserThread thread = Field<BrowserThread>(host, "_browserThread")!;
                    await thread.InvokeAsync(() => SendShortcut(host, host.Handle)).WaitAsync(TimeSpan.FromSeconds(3));
                    await UntilAsync(() => Field<KeyboardShortcutsForm>(main, "_keyboardShortcutsForm") is not null);
                    var second = Field<KeyboardShortcutsForm>(main, "_keyboardShortcutsForm")!;
                    Assert.Same(first, second);
                    Assert.True(second.Visible);
                    Assert.True(main.Enabled);
                    Assert.Equal(root.FullName, right.CurrentPath());
                    typeof(MainForm).GetMethod("HideMainWindowToTray", Instance)!.Invoke(main, null);
                    Assert.False(second.IsDisposed);
                    Assert.False(second.Visible);
                    Assert.Same(second, Field<KeyboardShortcutsForm>(main, "_keyboardShortcutsForm"));
                }
                finally
                {
                    Field<KeyboardShortcutsForm>(main, "_keyboardShortcutsForm")?.Close();
                    await Task.WhenAll(left.PrepareForDisposalAsync(), right.PrepareForDisposalAsync()).WaitAsync(TimeSpan.FromSeconds(8));
                    main.Close();
                }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PopupRestoresSavedSizeAndPositionAfterSettingsRoundTrip()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            var settings = new AppSettings();
            Rectangle expected;
            using (var first = new KeyboardShortcutsForm(settings))
            {
                first.Show(owner);
                Rectangle working = Screen.FromControl(first).WorkingArea;
                expected = new Rectangle(working.Left + 30, working.Top + 40,
                    Math.Min(1000, working.Width - 60), Math.Min(700, working.Height - 80));
                first.Bounds = expected;
                expected = first.Bounds;
                first.Close();
                Assert.False(first.IsDisposed);
                Assert.Equal(expected.Size, new Size(settings.KeyboardShortcutsPlacement!.Width, settings.KeyboardShortcutsPlacement.Height));
                first.Show(owner);
                Assert.Equal(expected, first.Bounds);
                first.Close();
            }
            var restoredSettings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
                System.Text.Json.JsonSerializer.Serialize(settings))!;
            using var restored = new KeyboardShortcutsForm(restoredSettings);
            restored.Show(owner);
            Assert.Equal(expected, restored.Bounds);
            Assert.NotEqual(IntPtr.Zero, NativeMethods.SendMessageI(restored.Handle, 0x007F /* WM_GETICON */,
                IntPtr.Zero /* ICON_SMALL */, IntPtr.Zero));
            restored.Close();
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task DarkPopupUsesThemedScrollbarAfterScrollingAndThemeChanges()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            ThemeManager.SetCurrent(ApplicationTheme.Dark);
            try
            {
                using var popup = new KeyboardShortcutsForm();
                popup.Show(owner);
                var grid = (DataGridView)popup.Controls.Find("dgvShortcuts", true).Single();
                Control Surface() => grid.Controls.Cast<Control>().Single(control =>
                    control.Name == "comparisonScrollBarTheme" && control.Visible);
                await UntilAsync(() => grid.Controls.Cast<Control>().Any(control =>
                    control.Name == "comparisonScrollBarTheme" && control.Visible));
                Control surface = Surface();
                Assert.True(surface.Height > surface.Width);
                grid.FirstDisplayedScrollingRowIndex = grid.RowCount - 1;
                Assert.True(surface.Visible);
                using var bitmap = new Bitmap(surface.Width, surface.Height);
                surface.DrawToBitmap(bitmap, surface.ClientRectangle);
                Color track = bitmap.GetPixel(0, bitmap.Height / 2);
                Assert.True(track.GetBrightness() < 0.4F, $"Scrollbar track was {track}.");
                // Foreground-lock rules can keep a test runner behind the
                // user's active app. Raise only this diagnostic window for
                // the pixel capture, without taking keyboard focus.
                popup.TopMost = true;
                await Task.Delay(100);
                using (var screen = new Bitmap(surface.Width, surface.Height))
                {
                    using (Graphics graphics = Graphics.FromImage(screen))
                        graphics.CopyFromScreen(surface.PointToScreen(Point.Empty), Point.Empty, screen.Size);
                    Color visibleTrack = screen.GetPixel(0, screen.Height / 2);
                    Assert.True(visibleTrack.GetBrightness() < 0.4F, $"On-screen scrollbar track was {visibleTrack}.");
                }
                string? diagnostics = Environment.GetEnvironmentVariable("MULTIEXPLORER_SHORTCUTS_DIAGNOSTICS");
                if (diagnostics is not null)
                {
                    Directory.CreateDirectory(diagnostics);
                    using var screen = new Bitmap(popup.Width, popup.Height);
                    using (Graphics graphics = Graphics.FromImage(screen))
                        graphics.CopyFromScreen(popup.Location, Point.Empty, screen.Size);
                    screen.Save(Path.Combine(diagnostics, "shortcuts-dark-onscreen.png"));
                }
                popup.TopMost = false;
                ThemeManager.SetCurrent(ApplicationTheme.Light);
                popup.ApplyTheme();
                Assert.DoesNotContain(grid.Controls.Cast<Control>(), control =>
                    control.Name == "comparisonScrollBarTheme" && control.Visible);
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                popup.ApplyTheme();
                Assert.True(Surface().Visible);
                popup.Close();
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Theory]
    [InlineData(96, 144, 150, 120, 1200, 750)]
    [InlineData(144, 96, 67, 53, 560, 333)]
    public void SavedPopupBoundsScaleWithMonitorDpi(int savedDpi, int currentDpi, int x, int y, int width, int height)
    {
        var placement = new KeyboardShortcutsPlacement("monitor", 100, 80, 800, 500, savedDpi);
        Rectangle restored = placement.RestoreBounds(new Rectangle(0, 0, 3000, 2000),
            new Size(560, 320), new Size(940, 620), currentDpi);
        Assert.Equal(new Rectangle(x, y, width, height), restored);
    }

    [Fact]
    public async Task DisconnectedSavedMonitorKeepsPopupInsideTheCurrentWorkingArea()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            using var popup = new KeyboardShortcutsForm(new AppSettings
            {
                KeyboardShortcutsPlacement = new("disconnected-monitor", int.MaxValue, int.MinValue,
                    int.MaxValue, int.MaxValue, 0),
            });
            popup.Show(owner);
            Assert.True(Screen.FromControl(popup).WorkingArea.Contains(popup.Bounds));
            popup.Close();
            return Task.CompletedTask;
        });
    }

    private static void SendShortcut(IMessageFilter filter, IntPtr window, bool handled = true)
    {
        byte[] original = new byte[256];
        Assert.True(NativeMethods.GetKeyboardState(original));
        try
        {
            byte[] keyboard = new byte[256];
            keyboard[(int)Keys.ControlKey] = 0x80;
            keyboard[(int)Keys.ShiftKey] = 0x80;
            Assert.True(NativeMethods.SetKeyboardState(keyboard));
            Message message = Message.Create(window, 0x0100, (IntPtr)Keys.K, IntPtr.Zero);
            Assert.Equal(handled, filter.PreFilterMessage(ref message));
        }
        finally { NativeMethods.SetKeyboardState(original); }
    }

    private static T? Field<T>(object instance, string name) => (T?)instance.GetType().GetField(name, Instance)!.GetValue(instance);

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
}

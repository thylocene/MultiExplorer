using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class BreadcrumbFolderPopupTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task RealSourceEnumeratesOnlyImmediateFoldersAndPublishesSortedPartialResultsOffThread()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.FolderDropdown.");
        try
        {
            for (int index = 0; index < 1200; index++)
                root.CreateSubdirectory($"Folder {index:D4}");
            root.CreateSubdirectory("Unicode 🗂 & books").CreateSubdirectory("not an immediate child");
            File.SetAttributes(root.CreateSubdirectory("hidden folder").FullName, FileAttributes.Hidden);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "not a folder.txt"), "fixture");
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                int uiThread = Environment.CurrentManagedThreadId;
                var progress = new CaptureProgress();
                await new BreadcrumbFolderSource().LoadAsync(root.FullName, progress, CancellationToken.None);
                var batches = progress.Batches.ToArray();
                Assert.True(batches.Length >= 2);
                Assert.InRange(batches[0].Batch.Folders.Length, 1, 32);
                Assert.All(batches, value =>
                {
                    Assert.NotEqual(uiThread, value.ThreadId);
                    string[] names = value.Batch.Folders.Select(folder => folder.Name).ToArray();
                    Assert.Equal(names.Order(StringComparer.OrdinalIgnoreCase), names);
                });
                BreadcrumbFolder[] folders = batches[^1].Batch.Folders;
                Assert.Equal(1202, folders.Length);
                Assert.Contains(folders, folder => folder.Name == "hidden folder");
                Assert.Contains(folders, folder => folder.Name == "Unicode 🗂 & books");
                Assert.All(folders, folder => Assert.Equal(root.FullName, Path.GetDirectoryName(folder.FullPath)));
                Assert.DoesNotContain(folders, folder => folder.Name is "not an immediate child" or "not a folder.txt");
                using var cancelled = new CancellationTokenSource();
                cancelled.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    new BreadcrumbFolderSource().LoadAsync(root.FullName, progress, cancelled.Token));
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task SlowSourceLeavesUiResponsiveAndAllowsChoosingAPartialResultBeforeCompletion()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var source = new ControlledSource();
            using var popup = Popup(source);
            string? chosen = null;
            bool disposedBeforeNavigation = false;
            popup.FolderChosen += (_, path) => { chosen = path; disposedBeforeNavigation = popup.IsDisposed; };
            popup.Show(owner);
            await source.Started.Task;
            Assert.True(popup.Visible);
            Assert.Contains("Loading", Find<Label>(popup, "lblStatus").Text);
            var heartbeat = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            owner.BeginInvoke(() => heartbeat.TrySetResult());
            await heartbeat.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Task.Run(() => source.Publish(Folders(32)));
            var list = Find<ListView>(popup, "lvwFolders");
            await UntilAsync(() => list.VirtualListSize == 32);
            Assert.False(source.Completed.Task.IsCompleted);
            Assert.True(list.VirtualMode);
            Assert.Equal("Folder 00017", list.Items[17].Text);
            list.EnsureVisible(17);
            Rectangle row = list.GetItemRect(17);
            Invoke(popup, "lvwFolders_MouseDown", list,
                new MouseEventArgs(MouseButtons.Left, 1, 8, row.Top + row.Height / 2, 0));
            Invoke(popup, "lvwFolders_MouseClick", list,
                new MouseEventArgs(MouseButtons.Left, 1, 8, row.Top + row.Height / 2, 0));
            Assert.Equal(@"C:\fixtures\Folder 00017", chosen);
            Assert.True(disposedBeforeNavigation);
            Assert.True(source.Token.IsCancellationRequested);
            await source.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(2));
        });
    }

    [Fact]
    public async Task LargeVirtualListScrollsToAnyFolderAndFiltersWithoutUsingStaleResults()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var source = new ControlledSource();
            using var popup = Popup(source);
            string? chosen = null;
            popup.FolderChosen += (_, path) => chosen = path;
            popup.Show(owner);
            await source.Started.Task;
            source.Publish(Folders(50000));
            source.Completed.TrySetResult();
            var list = Find<ListView>(popup, "lvwFolders");
            await UntilAsync(() => list.VirtualListSize == 50000);
            Assert.True(list.VirtualMode);
            list.EnsureVisible(49999);
            Assert.Equal("Folder 49999", list.Items[49999].Text);
            list.EnsureVisible(25000);
            Assert.Equal("Folder 25000", list.Items[25000].Text);
            var filter = Find<TextBox>(popup, "txtFilter");
            filter.Text = "Folder 0001";
            filter.Text = "folder 4999";
            Assert.True(Key(popup, Keys.Enter));
            Assert.Null(chosen);
            await UntilAsync(() => list.VirtualListSize == 10 && !Field<bool>(popup, "_filtering"));
            Assert.Equal("Folder 49990", list.Items[0].Text);
            Assert.Equal("Folder 49999", list.Items[9].Text);
            Assert.Contains("10 of", Find<Label>(popup, "lblStatus").Text);
            filter.Text = "no such folder";
            await UntilAsync(() => list.VirtualListSize == 0 && !Field<bool>(popup, "_filtering"));
            Assert.Equal("No matching folders", Find<Label>(popup, "lblStatus").Text);
            var clear = Find<RoundedButton>(popup, "btnClear");
            Assert.True(clear.Focus());
            Assert.Equal("Enter to clear", Find<Label>(popup, "lblHint").Text);
            Assert.True(Key(popup, Keys.Enter));
            Assert.Null(chosen);
            Assert.True(filter.Focused);
            Assert.Equal(50000, list.VirtualListSize);
            list.SelectedIndices.Clear();
            list.SelectedIndices.Add(25000);
            Assert.True(Key(popup, Keys.Enter));
            Assert.Equal(@"C:\fixtures\Folder 25000", chosen);
        });
    }

    [Fact]
    public async Task ArrivingFoldersCannotChangeTheFolderPressedByTheMouse()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var source = new ControlledSource();
            using var popup = Popup(source);
            string? chosen = null;
            popup.FolderChosen += (_, path) => chosen = path;
            popup.Show(owner);
            await source.Started.Task;
            source.Publish(Folders(500));
            var list = Find<ListView>(popup, "lvwFolders");
            await UntilAsync(() => list.VirtualListSize == 500);
            list.EnsureVisible(250);
            Rectangle row = list.GetItemRect(250);
            var mouse = new MouseEventArgs(MouseButtons.Left, 1, 8, row.Top + row.Height / 2, 0);
            Invoke(popup, "lvwFolders_MouseDown", list, mouse);
            BreadcrumbFolder[] extended = Folders(500)
                .Append(new("Folder 00249a", @"C:\fixtures\Folder 00249a"))
                .OrderBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            source.Publish(extended);
            await UntilAsync(() => list.VirtualListSize == 501);
            Assert.NotEqual("Folder 00250", list.GetItemAt(mouse.X, mouse.Y)?.Text);
            Invoke(popup, "lvwFolders_MouseClick", list, mouse);
            Assert.Equal(@"C:\fixtures\Folder 00250", chosen);
        });
    }

    [Fact]
    public async Task ProgressiveUpdatesKeepSelectionAndScrolledFolderStable()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var source = new ControlledSource();
            using var popup = Popup(source);
            popup.Show(owner);
            await source.Started.Task;
            source.Publish(Folders(500));
            var list = Find<ListView>(popup, "lvwFolders");
            await UntilAsync(() => list.VirtualListSize == 500);
            list.SelectedIndices.Clear();
            list.SelectedIndices.Add(250);
            list.TopItem = list.Items[240];
            string topName = list.TopItem!.Text;
            BreadcrumbFolder[] extended = [new("AAA first", @"C:\fixtures\AAA first"), .. Folders(700)];
            source.Publish(extended);
            await UntilAsync(() => list.VirtualListSize == 701);
            Assert.Equal("Folder 00250", list.Items[list.SelectedIndices[0]].Text);
            Assert.Equal(topName, list.TopItem!.Text);
            popup.Close();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedReadRetainsPartialResultsAndShowsUsefulStatus(bool accessDenied)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var source = new ControlledSource();
            using var popup = Popup(source);
            popup.Show(owner);
            await source.Started.Task;
            source.Publish(Folders(3));
            source.Completed.TrySetException(accessDenied
                ? new UnauthorizedAccessException("Simulated denial")
                : new IOException("Simulated disconnection"));
            var list = Find<ListView>(popup, "lvwFolders");
            await UntilAsync(() => !Field<bool>(popup, "_loading"));
            Assert.Equal(3, list.VirtualListSize);
            string status = Find<Label>(popup, "lblStatus").Text;
            Assert.Contains(accessDenied ? "denied" : "connection", status);
            Assert.True(popup.Visible);
            popup.Close();
        });
    }

    [Fact]
    public async Task EmptyFolderAndEscapeAreHandledWithoutNavigation()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var source = new ControlledSource();
            using var popup = Popup(source);
            bool navigated = false;
            popup.FolderChosen += (_, _) => navigated = true;
            popup.Show(owner);
            await source.Started.Task;
            source.Publish([]);
            source.Completed.TrySetResult();
            await UntilAsync(() => !Field<bool>(popup, "_loading"));
            Assert.Equal("No subfolders", Find<Label>(popup, "lblStatus").Text);
            Assert.True(Key(popup, Keys.Enter));
            Assert.False(navigated);
            Assert.True(Key(popup, Keys.Escape));
            Assert.True(popup.IsDisposed);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BreadcrumbNavigationOrDisposalClosesThePopupAndIgnoresLateResults(bool dispose)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var source = new ControlledSource(ignoreCancellation: true);
            using var bar = new PathBar(source) { Width = 700 };
            owner.Controls.Add(bar);
            bar.SetPath(@"C:\fixtures\current");
            using (var bitmap = new Bitmap(bar.Width, bar.Height)) bar.DrawToBitmap(bitmap, bar.ClientRectangle);
            typeof(PathBar).GetMethod("ShowSeparatorMenu", Instance)!.Invoke(bar, [1]);
            BreadcrumbFolderPopup popup = Field<BreadcrumbFolderPopup>(bar, "_folderPopup");
            popup.Location = new(-30000, -30000);
            await source.Started.Task;
            Assert.Equal(@"C:\fixtures", source.Path);
            if (dispose) bar.Dispose();
            else bar.SetPath(@"C:\elsewhere");
            Assert.True(popup.IsDisposed);
            Assert.True(source.Token.IsCancellationRequested);
            source.Publish(Folders(100));
            source.Completed.TrySetResult();
            await source.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Task.Delay(150);
            Assert.Null(Field<BreadcrumbFolderPopup?>(bar, "_folderPopup"));
            Assert.DoesNotContain(Application.OpenForms.Cast<Form>(), form => form is BreadcrumbFolderPopup);
        });
    }

    [Fact]
    public async Task BreadcrumbChoiceNavigatesOnlyAfterTheDropdownCloses()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var source = new ControlledSource();
            using var bar = new PathBar(source) { Width = 700 };
            owner.Controls.Add(bar);
            bar.SetPath(@"C:\fixtures\current");
            using (var bitmap = new Bitmap(bar.Width, bar.Height)) bar.DrawToBitmap(bitmap, bar.ClientRectangle);
            typeof(PathBar).GetMethod("ShowSeparatorMenu", Instance)!.Invoke(bar, [1]);
            BreadcrumbFolderPopup popup = Field<BreadcrumbFolderPopup>(bar, "_folderPopup");
            popup.Location = new(-30000, -30000);
            await source.Started.Task;
            source.Publish(Folders(32));
            var list = Find<ListView>(popup, "lvwFolders");
            await UntilAsync(() => list.VirtualListSize == 32);
            string? navigated = null;
            bar.Navigate += (_, path) =>
            {
                Assert.True(popup.IsDisposed);
                Assert.Null(Field<BreadcrumbFolderPopup?>(bar, "_folderPopup"));
                navigated = path;
            };
            Assert.True(Key(popup, Keys.Enter));
            Assert.Null(navigated);
            await UntilAsync(() => navigated is not null);
            Assert.Equal(@"C:\fixtures\Folder 00000", navigated);
            Assert.True(source.Token.IsCancellationRequested);
            Assert.Equal([@"C:\fixtures\current"], bar.GetHistory());
        });
    }

    [Theory]
    [InlineData(1F, false)]
    [InlineData(1.5F, false)]
    [InlineData(2F, false)]
    [InlineData(2.5F, false)]
    [InlineData(1F, true)]
    [InlineData(1.5F, true)]
    [InlineData(2F, true)]
    [InlineData(2.5F, true)]
    public async Task PopupRemainsReadableAndThemedAtSupportedScales(float scale, bool dark)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                var source = new ControlledSource();
                using var popup = new BreadcrumbFolderPopup(@"C:\Library\Books", source)
                {
                    Location = new(-30000, -30000),
                };
                popup.Show(owner);
                await source.Started.Task;
                popup.Scale(new SizeF(scale, scale));
                using var font = new Font(popup.Font.FontFamily, popup.Font.Size * scale);
                popup.Font = font;
                popup.PerformLayout();
                string[] displayNames = ["Architecture & design", "Art and photography", "Biographies",
                    "Business & finance", "Computing", "Cooking & food", "Fiction", "History",
                    "Languages", "Mathematics", "Science", "Travel"];
                BreadcrumbFolder[] entries = Folders(500);
                for (int index = 0; index < displayNames.Length; index++)
                    entries[index] = new(displayNames[index], Path.Combine(@"C:\Library\Books", displayNames[index]));
                source.Publish(entries);
                source.Completed.TrySetResult();
                var list = Find<ListView>(popup, "lvwFolders");
                await UntilAsync(() => list.VirtualListSize == 500);
                Assert.Equal(AutoScaleMode.Dpi, popup.AutoScaleMode);
                Assert.Equal(ThemeManager.Surface, list.BackColor);
                Assert.Equal(ThemeManager.Text, list.ForeColor);
                foreach (Control control in new Control[] { list, Find<TextBox>(popup, "txtFilter"),
                    Find<Label>(popup, "lblFilter"), Find<Label>(popup, "lblParent"),
                    Find<Label>(popup, "lblStatus"), Find<Label>(popup, "lblHint") })
                {
                    Rectangle bounds = popup.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
                    Assert.True(popup.ClientRectangle.Contains(bounds), $"{control.Name}: {bounds}, popup {popup.ClientRectangle}");
                    // The native borderless edit control uses its own font
                    // metrics, which can be one pixel shorter than GDI text.
                    int requiredHeight = control is TextBox textBox ? textBox.PreferredHeight
                        : TextRenderer.MeasureText("Folder", control.Font).Height;
                    Assert.True(control.Height >= requiredHeight,
                        $"{control.Name}: height={control.Height}, required={requiredHeight}, scale={scale}");
                }
                Assert.Equal(@"C:\Library\Books", Find<Label>(popup, "lblParent").Text);
                Assert.True(list.GetItemRect(0).Height >= TextRenderer.MeasureText("Folder", list.Font).Height + 4);
                Rectangle hovered = list.GetItemRect(1);
                Invoke(popup, "lvwFolders_MouseMove", list,
                    new MouseEventArgs(MouseButtons.None, 0, 8, hovered.Top + hovered.Height / 2, 0));
                Assert.Equal(0, NativeMethods.GetWindowLong(list.Handle, NativeMethods.GWL_STYLE) & 0x00100000 /* WS_HSCROLL */);
                string? captureDirectory = Environment.GetEnvironmentVariable("MULTIEXPLORER_FOLDER_DROPDOWN_CAPTURE_DIR");
                using (var bitmap = new Bitmap(popup.Width, popup.Height))
                {
                    popup.DrawToBitmap(bitmap, popup.ClientRectangle);
                    if (!string.IsNullOrWhiteSpace(captureDirectory))
                    {
                        Directory.CreateDirectory(captureDirectory);
                        bitmap.Save(Path.Combine(captureDirectory, $"folders-{dark}-{scale.ToString(System.Globalization.CultureInfo.InvariantCulture)}.png"));
                    }
                    AssertOutlinedBottomCorners(popup, bitmap);
                    Point listOrigin = popup.PointToClient(list.PointToScreen(Point.Empty));
                    Rectangle firstRow = list.GetItemRect(0);
                    Assert.Equal(ThemeManager.ActiveSelection.ToArgb(), bitmap.GetPixel(
                        listOrigin.X + 2, listOrigin.Y + firstRow.Top + firstRow.Height / 2).ToArgb());
                }
                foreach (Control focusTarget in new Control[] { Find<TextBox>(popup, "txtFilter"), list })
                {
                    Assert.True(focusTarget.Focus());
                    AssertFlatSelectedRow(list);
                }
                Find<TextBox>(popup, "txtFilter").Focus();
                var filter = Find<TextBox>(popup, "txtFilter");
                filter.Text = "photography";
                await UntilAsync(() => list.VirtualListSize == 1 && !Field<bool>(popup, "_filtering"));
                var clear = Find<RoundedButton>(popup, "btnClear");
                Assert.True(clear.Visible);
                Assert.True(clear.Width >= TextRenderer.MeasureText(clear.Text, clear.Font).Width);
                if (!string.IsNullOrWhiteSpace(captureDirectory))
                {
                    using var filtered = new Bitmap(popup.Width, popup.Height);
                    popup.DrawToBitmap(filtered, popup.ClientRectangle);
                    filtered.Save(Path.Combine(captureDirectory, $"filtered-{dark}-{scale.ToString(System.Globalization.CultureInfo.InvariantCulture)}.png"));
                }
                clear.PerformClick();
                Assert.Equal(500, list.VirtualListSize);
                Assert.True(filter.Focused);
                popup.Close();
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    private static unsafe void AssertFlatSelectedRow(ListView list)
    {
        Assert.True(list.Items[0].Selected);
        Rectangle row = list.GetItemRect(0);
        using var image = new Bitmap(list.ClientSize.Width, row.Bottom);
        using (Graphics graphics = Graphics.FromImage(image))
        {
            graphics.Clear(Color.Magenta);
            IntPtr dc = graphics.GetHdc();
            try
            {
                var draw = new FolderCustomDraw
                {
                    Header = new NotificationHeader { Window = list.Handle, Code = -12 },
                    Stage = 0x00010001, // CDDS_ITEMPREPAINT
                    DeviceContext = dc,
                    Bounds = default, // Native Details notifications can omit the row rectangle.
                    ItemState = (uint)(ListViewItemStates.Selected
                        | (list.Focused ? ListViewItemStates.Focused : 0)),
                };
                Assert.Equal((IntPtr)0x0004 /* CDRF_SKIPDEFAULT */,
                    NativeMethods.SendMessageI(list.Handle, 0x204E /* WM_REFLECT_NOTIFY */,
                        IntPtr.Zero, (IntPtr)(&draw)));
            }
            finally { graphics.ReleaseHdc(dc); }
        }
        foreach (int x in new[] { 1, image.Width - 2 })
        foreach (int y in new[] { row.Top, row.Top + row.Height / 2, row.Bottom - 1 })
            Assert.Equal(ThemeManager.ActiveSelection.ToArgb(), image.GetPixel(x, y).ToArgb());
    }

    private static void AssertOutlinedBottomCorners(Form popup, Bitmap image)
    {
        static int Distance(Color a, Color b) =>
            Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
        int radius = (int)Math.Round(PopupVisuals.CornerRadiusLogical * popup.DeviceDpi / 96F);
        int left = 0, right = 0;
        for (int x = 2; x < radius - 1; x++)
        for (int y = image.Height - radius + 1; y < image.Height - 1; y++)
        {
            Color first = image.GetPixel(x, y);
            Color last = image.GetPixel(image.Width - 1 - x, y);
            if (Distance(first, ThemeManager.Border) < Distance(first, ThemeManager.Surface)) left++;
            if (Distance(last, ThemeManager.Border) < Distance(last, ThemeManager.Surface)) right++;
        }
        Assert.True(left >= radius / 4, $"Bottom-left corner has only {left} outline pixels.");
        Assert.True(right >= radius / 4, $"Bottom-right corner has only {right} outline pixels.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotificationHeader
    {
        internal IntPtr Window;
        internal nuint Id;
        internal int Code;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FolderCustomDraw
    {
        internal NotificationHeader Header;
        internal uint Stage;
        internal IntPtr DeviceContext;
        internal NativeMethods.RECT Bounds;
        internal nuint Item;
        internal uint ItemState;
        internal IntPtr ItemParameter;
    }

    private static BreadcrumbFolderPopup Popup(ControlledSource source) =>
        new(@"C:\fixtures", source) { Location = new(-30000, -30000) };

    private static BreadcrumbFolder[] Folders(int count) => Enumerable.Range(0, count)
        .Select(index => new BreadcrumbFolder($"Folder {index:D5}", $@"C:\fixtures\Folder {index:D5}")).ToArray();

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(15, timeout.Token);
    }

    private static T Find<T>(Form popup, string name) where T : Control =>
        (T)popup.Controls.Find(name, true).Single();
    private static T Field<T>(object value, string name) =>
        (T)value.GetType().GetField(name, Instance)!.GetValue(value)!;
    private static object? Invoke(object value, string name, params object[] arguments) =>
        value.GetType().GetMethod(name, Instance)!.Invoke(value, arguments);
    private static bool Key(Form popup, Keys key) => (bool)typeof(BreadcrumbFolderPopup)
        .GetMethod("ProcessCmdKey", Instance)!.Invoke(popup, [new Message(), key])!;

    private sealed class CaptureProgress : IProgress<BreadcrumbFolderBatch>
    {
        internal ConcurrentQueue<(BreadcrumbFolderBatch Batch, int ThreadId)> Batches { get; } = new();
        public void Report(BreadcrumbFolderBatch value) => Batches.Enqueue((value, Environment.CurrentManagedThreadId));
    }

    private sealed class ControlledSource(bool ignoreCancellation = false) : IBreadcrumbFolderSource
    {
        private IProgress<BreadcrumbFolderBatch>? _progress;
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken Token { get; private set; }
        internal string? Path { get; private set; }
        public async Task LoadAsync(string path, IProgress<BreadcrumbFolderBatch> progress, CancellationToken cancellationToken)
        {
            Path = path;
            Token = cancellationToken;
            _progress = progress;
            Started.TrySetResult();
            try
            {
                if (ignoreCancellation) await Completed.Task;
                else await Completed.Task.WaitAsync(cancellationToken);
            }
            finally { Stopped.TrySetResult(); }
        }
        internal void Publish(BreadcrumbFolder[] folders) => _progress!.Report(new(folders));
    }
}

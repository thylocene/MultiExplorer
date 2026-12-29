using System.Globalization;
using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class PathBarScrollingTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string LongPath = @"C:\folder1\folder2\folder3\folder4\folder5\This is a long folder name\This is another long folder name\This is a yet another long folder name";
    private const string VeryDeepPath = LongPath + @"\This is a yet another long folder name\This is a yet another long folder name - deep1\This is a yet another long folder name - deep2\This is a yet another xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx";

    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.5f, false)]
    [InlineData(2f, false)]
    [InlineData(2.5f, false)]
    [InlineData(1f, true)]
    [InlineData(1.5f, true)]
    [InlineData(2f, true)]
    [InlineData(2.5f, true)]
    public async Task DraggingScrollbarRevealsAndNavigatesToMiddleFolders(float scale, bool dark)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var bar = new PathBar();
                owner.Controls.Add(bar);
                using var font = new Font(bar.Font.FontFamily, bar.Font.Size * scale, bar.Font.Style);
                bar.Font = font;
                bar.Size = new((int)Math.Round(620 * scale), (int)Math.Round(bar.Height * scale));
                owner.ClientSize = new(bar.Width + 32, bar.Height + 48);
                bar.SetPath(VeryDeepPath);
                PaintAndDispose(bar);
                Rectangle track = Field<Rectangle>(bar, "_scrollTrack");
                Rectangle thumb = Field<Rectangle>(bar, "_scrollThumb");
                Rectangle viewport = Field<Rectangle>(bar, "_breadcrumbViewport");
                Assert.True(track.Width > thumb.Width && thumb.Width > 0 && track.Height > 0);
                Assert.True(track.Top >= viewport.Bottom && track.Bottom < bar.Height);
                int middle = Segments(bar).Count / 2;
                var target = Segments(bar)[middle];
                int maximumOffset = Field<int>(bar, "_totalBreadcrumbWidth") - viewport.Width;
                int desiredOffset = Math.Clamp(Field<int>(bar, "_scrollOffset") + target.Hit.Left
                    - viewport.Left - (viewport.Width - target.Hit.Width) / 2, 0, maximumOffset);
                int pointerX = track.Left + thumb.Width / 2 + (int)Math.Round(
                    (double)desiredOffset / maximumOffset * (track.Width - thumb.Width));
                int pointerY = Center(track).Y;
                var navigated = new List<string>();
                bar.Navigate += (_, path) => navigated.Add(path);
                Click(bar, Center(thumb));
                Invoke(bar, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, pointerX, pointerY, 0));
                Invoke(bar, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, pointerX, pointerY, 0));
                Assert.False(Field<bool>(bar, "_draggingScrollbar"));
                Assert.False(bar.Capture);
                int offset = Field<int>(bar, "_scrollOffset");
                Assert.InRange(offset, 1, maximumOffset - 1);
                Assert.Empty(navigated);
                Assert.False(Field<TextBox>(bar, "_editor").Visible);
                using (Bitmap bitmap = Paint(bar))
                    Capture(bitmap, $"drag-{dark}-{scale.ToString(CultureInfo.InvariantCulture)}-middle");
                Rectangle visibleTarget = Segments(bar)[middle].Hit;
                Assert.True(visibleTarget.Left >= viewport.Left && visibleTarget.Right <= viewport.Right);
                Click(bar, Center(visibleTarget));
                Assert.Equal([target.FullPath], navigated);
                bar.SetPath(VeryDeepPath);
                PaintAndDispose(bar);
                Assert.Equal(offset, Field<int>(bar, "_scrollOffset"));

                // A track click also selects an intermediate position in one gesture.
                Click(bar, Center(track));
                Invoke(bar, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, Center(track).X, pointerY, 0));
                Assert.InRange(Field<int>(bar, "_scrollOffset"), 1, maximumOffset - 1);
                Assert.Equal([VeryDeepPath], bar.GetHistory());
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.5f, false)]
    [InlineData(2f, false)]
    [InlineData(2.5f, false)]
    [InlineData(1f, true)]
    [InlineData(1.5f, true)]
    [InlineData(2f, true)]
    [InlineData(2.5f, true)]
    public async Task LongPath_RevealsDeepestFolderAndScrollsWithoutClickingHiddenFolders(float scale, bool dark)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(form =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var bar = new PathBar();
                form.Controls.Add(bar);
                using var font = new Font(bar.Font.FontFamily, bar.Font.Size * scale, bar.Font.Style);
                bar.Font = font;
                bar.Size = new((int)Math.Round(620 * scale), (int)Math.Round(bar.Height * scale));
                form.ClientSize = new(bar.Width + 32, bar.Height + 48);
                bar.SetPath(LongPath);
                using Bitmap initial = Paint(bar);
                Capture(initial, $"{dark}-{scale.ToString(CultureInfo.InvariantCulture)}-deepest");

                Rectangle viewport = Field<Rectangle>(bar, "_breadcrumbViewport");
                Rectangle bin = Field<Rectangle>(bar, "_binHit");
                Rectangle track = Field<Rectangle>(bar, "_scrollTrack");
                Assert.Empty(bar.Controls.OfType<RoundedButton>().Where(button => button.Visible));
                Assert.True(bin.Right <= viewport.Left);
                Assert.True(track.Width > 0);
                AssertCurrentFolderVisible(bar);
                Assert.Equal(LongPath, bar.AccessibleDescription);
                int initialOffset = Field<int>(bar, "_scrollOffset");
                var navigated = new List<string>();
                bar.Navigate += (_, path) => navigated.Add(path);
                Invoke(bar, "OnMouseWheel", new HandledMouseEventArgs(MouseButtons.None, 0,
                    viewport.Left + 20, viewport.Top + viewport.Height / 2, 120));
                using (Bitmap middle = Paint(bar))
                    Capture(middle, $"{dark}-{scale.ToString(CultureInfo.InvariantCulture)}-middle");
                Assert.True(Field<int>(bar, "_scrollOffset") < initialOffset);
                Assert.Empty(navigated);
                Assert.False(Field<TextBox>(bar, "_editor").Visible);
                foreach (Point point in new[] { Center(bin), Center(track), new Point(bar.Width - 1, 1) })
                {
                    Assert.Equal(-1, Invoke(bar, "HitTest", point));
                    Assert.Equal(-1, Invoke(bar, "HitTestSep", point));
                }

                Assert.True(ProcessKey(bar, Keys.Home));
                Assert.Equal(0, Field<int>(bar, "_scrollOffset"));
                Assert.False(Field<TextBox>(bar, "_editor").Visible);
                using (Bitmap root = Paint(bar))
                {
                    Capture(root, $"{dark}-{scale.ToString(CultureInfo.InvariantCulture)}-root");
                    // Offscreen text must not paint across the pinned Bin icon.
                    for (int y = 3; y < bin.Bottom - 3; y++)
                        for (int x = bin.Left; x < bin.Right; x++)
                            Assert.Equal(initial.GetPixel(x, y), root.GetPixel(x, y));
                }
                Click(bar, Center(Segments(bar)[0].Hit));
                Assert.Equal([@"C:\"], navigated);

                var wheel = new HandledMouseEventArgs(MouseButtons.None, 0,
                    viewport.Left + 20, bar.Height / 2, -120);
                Invoke(bar, "OnMouseWheel", wheel);
                Assert.True(wheel.Handled);
                Assert.True(Field<int>(bar, "_scrollOffset") > 0);
                Assert.True(ProcessKey(bar, Keys.End));
                AssertAtEnd(bar);
                AssertCurrentFolderVisible(bar);
                Click(bar, Center(Segments(bar)[^1].Hit));
                Assert.Equal([@"C:\", LongPath], navigated);
                Assert.Equal([LongPath], bar.GetHistory());
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task RepaintKeepsManualPositionAndResizeNavigationAndEditorRevealTheCurrentFolder()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(form =>
        {
            using var bar = new PathBar { Width = 620 };
            form.Controls.Add(bar);
            bar.SetPath(LongPath);
            PaintAndDispose(bar);
            Invoke(bar, "OnMouseWheel", new HandledMouseEventArgs(MouseButtons.None, 0, 100, 10, 120));
            int manualOffset = Field<int>(bar, "_scrollOffset");
            bar.SetPath(LongPath);
            PaintAndDispose(bar);
            PaintAndDispose(bar);
            Assert.Equal(manualOffset, Field<int>(bar, "_scrollOffset"));

            bar.Width = 440;
            PaintAndDispose(bar);
            AssertAtEnd(bar);
            bar.Width = 2800;
            PaintAndDispose(bar);
            Assert.True(Field<Rectangle>(bar, "_scrollTrack").IsEmpty);
            Assert.Equal(0, Field<int>(bar, "_scrollOffset"));
            AssertCurrentFolderVisible(bar);

            bar.Width = 620;
            bar.SetPath(LongPath + @"\Final");
            PaintAndDispose(bar);
            AssertAtEnd(bar);
            AssertCurrentFolderVisible(bar);
            Invoke(bar, "OnMouseWheel", new HandledMouseEventArgs(MouseButtons.None, 0, 100, 10, 120));
            bar.EditAddress();
            Assert.True(Field<Rectangle>(bar, "_scrollTrack").IsEmpty);
            var editor = Field<TextBox>(bar, "_editor");
            Assert.Equal(LongPath + @"\Final", editor.Text);
            Invoke(bar, "OnEditorKeyDown", editor, new KeyEventArgs(Keys.Escape));
            PaintAndDispose(bar);
            Assert.False(editor.Visible);
            AssertAtEnd(bar);

            bar.SetPath(@"C:\folder1");
            PaintAndDispose(bar);
            Assert.True(Field<Rectangle>(bar, "_scrollTrack").IsEmpty);
            Assert.Equal(0, Field<int>(bar, "_scrollOffset"));
            AssertCurrentFolderVisible(bar);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(@"\\192.0.2.1\share\folder1\folder2\folder3\folder4\folder5\A long folder name\Another long folder name\Deepest folder")]
    [InlineData(@"C:\folder1\folder2\folder3\folder4\folder5\An archive with a long name.zip\Another long folder name\Deepest folder")]
    [InlineData(@"C:\A single folder name that is wider than the whole address bar and still needs to be readable by scrolling across it from beginning to end")]
    public async Task KeyboardAndHorizontalWheelCanReachEitherEndWithoutEnumeratingThePath(string path)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(form =>
        {
            using var bar = new PathBar { Width = 300 };
            form.Controls.Add(bar);
            bar.SetPath(path);
            PaintAndDispose(bar);
            AssertAtEnd(bar);
            Assert.True(ProcessKey(bar, Keys.Home));
            Assert.Equal(0, Field<int>(bar, "_scrollOffset"));

            // This sends a horizontal gesture to this control only. UNC input
            // is parsed lexically; the test never opens a menu or network share.
            Invoke(bar, "WndProc", Message.Create(bar.Handle, 0x020E, (IntPtr)(120 << 16), IntPtr.Zero));
            Assert.True(Field<int>(bar, "_scrollOffset") > 0);
            Assert.True(ProcessKey(bar, Keys.End));
            AssertAtEnd(bar);
            Assert.True(ProcessKey(bar, Keys.Left));
            int offset = Field<int>(bar, "_scrollOffset");
            Assert.True(ProcessKey(bar, Keys.Right));
            Assert.True(Field<int>(bar, "_scrollOffset") > offset);
            Assert.Equal([path], bar.GetHistory());
            Assert.False(Field<TextBox>(bar, "_editor").Visible);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VeryDeepPathsRepaintWithoutRebuildingAncestorStringsAndKeepMiddleTargetsAligned(bool dark)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var bar = new PathBar { Width = 620 };
                owner.Controls.Add(bar);
                string path = @"C:\" + string.Join('\\', Enumerable.Repeat("a-folder-name-with-length", 1000));
                bar.SetPath(path);
                using var bitmap = new Bitmap(bar.Width, bar.Height);
                using Graphics graphics = Graphics.FromImage(bitmap);
                using var paintArgs = new PaintEventArgs(graphics, bar.ClientRectangle);
                MethodInfo paint = typeof(PathBar).GetMethod("OnPaint", Instance)!;
                object[] arguments = [paintArgs];
                for (int iteration = 0; iteration < 3; iteration++) paint.Invoke(bar, arguments);
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int iteration = 0; iteration < 6; iteration++) paint.Invoke(bar, arguments);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.InRange(allocated, 0, 128 * 1024);
                var segments = Field<List<(Rectangle Hit, int PathLength, string Display)>>(bar, "_segs");
                Assert.Equal(1001, segments.Count);
                Rectangle viewport = Field<Rectangle>(bar, "_breadcrumbViewport");
                Rectangle track = Field<Rectangle>(bar, "_scrollTrack");
                Rectangle thumb = Field<Rectangle>(bar, "_scrollThumb");
                var target = segments[500];
                int maximumOffset = Field<int>(bar, "_totalBreadcrumbWidth") - viewport.Width;
                int desiredOffset = Field<int>(bar, "_scrollOffset") + target.Hit.Left - viewport.Left
                    - (viewport.Width - target.Hit.Width) / 2;
                int pointerX = track.Left + thumb.Width / 2 + (int)Math.Round(
                    (double)desiredOffset / maximumOffset * (track.Width - thumb.Width));
                Click(bar, Center(thumb));
                Invoke(bar, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, pointerX, Center(track).Y, 0));
                Invoke(bar, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, pointerX, Center(track).Y, 0));
                paint.Invoke(bar, arguments);
                Rectangle hit = segments[500].Hit;
                Assert.True(hit.Left >= viewport.Left && hit.Right <= viewport.Right);
                var navigated = new List<string>();
                bar.Navigate += (_, destination) => navigated.Add(destination);
                Click(bar, Center(hit));
                Assert.Equal([path[..target.PathLength]], navigated);
                Assert.Equal([path], bar.GetHistory());
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(@"C:\folder1\folder2\")]
    [InlineData(@"\\192.0.2.1\share\folder1\folder2")]
    [InlineData(@"\\?\C:\folder1\folder2")]
    [InlineData(@"\\?\UNC\192.0.2.1\share\folder1\folder2")]
    public async Task CachedBreadcrumbPrefixesPreserveDriveAndShareRootsAndTrailingSeparators(string path)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            using var bar = new PathBar { Width = 1600 };
            owner.Controls.Add(bar);
            bar.SetPath(path);
            PaintAndDispose(bar);
            var segments = Segments(bar);
            Assert.Equal(3, segments.Count);
            string normalized = Path.GetFullPath(path);
            Assert.Equal(Path.GetPathRoot(normalized), segments[0].FullPath);
            Assert.Equal(Path.TrimEndingDirectorySeparator(normalized), segments[^1].FullPath);
            var separators = Field<List<(Rectangle Hit, int SegIndex)>>(bar, "_seps");
            for (int index = 0; index < separators.Count; index++)
            {
                Assert.Equal(index, Invoke(bar, "HitTestSep", Center(separators[index].Hit)));
                Assert.Equal(-1, Invoke(bar, "HitTest", Center(separators[index].Hit)));
            }
            var navigated = new List<string>();
            bar.Navigate += (_, destination) => navigated.Add(destination);
            foreach (var segment in segments) Click(bar, Center(segment.Hit));
            Assert.Equal(segments.Select(segment => segment.FullPath), navigated);
            return Task.CompletedTask;
        });
    }

    private static void AssertAtEnd(PathBar bar) =>
        Assert.Equal(Math.Max(0, Field<int>(bar, "_totalBreadcrumbWidth")
            - Field<Rectangle>(bar, "_breadcrumbViewport").Width), Field<int>(bar, "_scrollOffset"));

    private static void AssertCurrentFolderVisible(PathBar bar)
    {
        Rectangle viewport = Field<Rectangle>(bar, "_breadcrumbViewport");
        Rectangle last = Segments(bar)[^1].Hit;
        Assert.True(last.Left >= viewport.Left && last.Right <= viewport.Right,
            $"Current folder {last} is not fully visible in {viewport}.");
    }

    private static List<(Rectangle Hit, string FullPath, string Display)> Segments(PathBar bar)
    {
        string path = Field<string>(bar, "_breadcrumbPath");
        return Field<List<(Rectangle Hit, int PathLength, string Display)>>(bar, "_segs")
            .Select(segment => (segment.Hit, path[..segment.PathLength], segment.Display)).ToList();
    }

    private static Point Center(Rectangle bounds) => new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
    private static void Click(PathBar bar, Point point) =>
        Invoke(bar, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));

    private static bool ProcessKey(PathBar bar, Keys key) =>
        (bool)Invoke(bar, "ProcessCmdKey", Message.Create(bar.Handle, 0x0100, (IntPtr)key, IntPtr.Zero), key)!;

    private static T Field<T>(PathBar bar, string name) => (T)typeof(PathBar).GetField(name, Instance)!.GetValue(bar)!;
    private static object? Invoke(PathBar bar, string name, params object[] arguments) =>
        typeof(PathBar).GetMethod(name, Instance)!.Invoke(bar, arguments);

    private static Bitmap Paint(PathBar bar)
    {
        var bitmap = new Bitmap(bar.Width, bar.Height);
        bar.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        return bitmap;
    }

    private static void PaintAndDispose(PathBar bar)
    {
        using Bitmap bitmap = Paint(bar);
    }

    private static void Capture(Bitmap bitmap, string name)
    {
        string? directory = Environment.GetEnvironmentVariable("MULTIEXPLORER_PATHBAR_CAPTURE");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        bitmap.Save(Path.Combine(directory, "pathbar-" + name + ".png"));
    }
}

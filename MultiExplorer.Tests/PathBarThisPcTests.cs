using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class PathBarThisPcTests
{
    private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;

    [Theory]
    [InlineData(false, 1F)]
    [InlineData(false, 1.5F)]
    [InlineData(false, 2F)]
    [InlineData(false, 2.5F)]
    [InlineData(true, 1F)]
    [InlineData(true, 1.5F)]
    [InlineData(true, 2F)]
    [InlineData(true, 2.5F)]
    public async Task PrefixAndTrailingArrowRemainSeparateFromPathsAndDropTargets(bool dark, float scale)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                var folders = new ImmediateSource();
                var computer = new ImmediateSource();
                using var bar = new PathBar(folders, computer);
                owner.Controls.Add(bar);
                using var font = new Font(bar.Font.FontFamily, bar.Font.Size * scale, bar.Font.Style);
                bar.Font = font;
                bar.Size = new((int)(700 * scale), (int)(bar.Height * scale));
                const string path = @"C:\Library\Books";
                bar.SetPath(path);
                using Bitmap bitmap = Paint(bar);
                Rectangle prefix = Field<Rectangle>(bar, "_thisPcHit");
                Rectangle rootArrow = Field<Rectangle>(bar, "_thisPcSeparatorHit");
                Rectangle viewport = Field<Rectangle>(bar, "_breadcrumbViewport");
                Assert.True(prefix.Width > 0 && prefix.Right == rootArrow.Left);
                Assert.Equal(viewport.Left, prefix.Left);
                Assert.Null(bar.GetArchiveDropDestination(Center(prefix)));
                Assert.Null(bar.GetArchiveDropDestination(Center(rootArrow)));
                var segments = Field<List<(Rectangle Hit, int PathLength, string Display)>>(bar, "_segs");
                var separators = Field<List<(Rectangle Hit, int SegIndex)>>(bar, "_seps");
                Assert.Equal(rootArrow.Right, segments[0].Hit.Left);
                Assert.Equal(segments.Count, separators.Count);
                Assert.Equal(segments.Count - 1, separators[^1].SegIndex);
                Assert.True(separators[^1].Hit.Right <= viewport.Right);
                Assert.Equal(path, bar.GetArchiveDropDestination(Center(separators[^1].Hit)));
                Assert.Equal([path], bar.GetHistory());
                Assert.Equal(path, bar.AccessibleDescription);
                Assert.Equal(0, folders.Calls + computer.Calls);
                bar.EditAddress();
                Assert.Equal(path, Field<TextBox>(bar, "_editor").Text);
                bar.DismissHistoryPopup();
                string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_PATHBAR_CAPTURE");
                if (!string.IsNullOrWhiteSpace(captures))
                {
                    Directory.CreateDirectory(captures);
                    bitmap.Save(Path.Combine(captures, $"thispc-{dark}-{scale}.png"));
                }
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThisPcOpensItsOwnSourceAndNavigatesAfterClosing(bool arrow)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var folders = new ImmediateSource();
            var computer = new ImmediateSource();
            using var bar = new PathBar(folders, computer) { Width = 700 };
            owner.Controls.Add(bar);
            bar.SetPath(@"C:\Library\Books");
            using (Bitmap bitmap = Paint(bar)) { }
            string? navigated = null;
            Click(bar, Center(Field<Rectangle>(bar, arrow ? "_thisPcSeparatorHit" : "_thisPcHit")));
            var popup = Field<BreadcrumbFolderPopup>(bar, "_folderPopup");
            bar.Navigate += (_, target) =>
            {
                Assert.True(popup.IsDisposed);
                navigated = target;
            };
            await UntilAsync(() => popup.Controls.Find("lvwFolders", true).OfType<ListView>().Single().VirtualListSize == 1);
            Assert.Equal(ThisPcFolderSource.RootPath, computer.Path);
            Assert.Equal(0, folders.Calls);
            Assert.Equal("This PC", popup.Controls.Find("lblParent", true).Single().Text);
            Invoke(popup, "ProcessCmdKey", Message.Create(popup.Handle, 0x0100, (IntPtr)Keys.Enter, IntPtr.Zero), Keys.Enter);
            await UntilAsync(() => navigated is not null);
            Assert.Equal(@"C:\Destination", navigated);
            Assert.False(Field<bool>(bar, "_editing"));
        });
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Library\Books")]
    [InlineData(@"\\192.0.2.1\share\folder")]
    public async Task TrailingArrowLoadsCurrentFolderAndCancelsOnPathChange(string path)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var folders = new ImmediateSource();
            using var bar = new PathBar(folders, new ImmediateSource()) { Width = 1200 };
            owner.Controls.Add(bar);
            bar.SetPath(path);
            using (Bitmap bitmap = Paint(bar)) { }
            var separators = Field<List<(Rectangle Hit, int SegIndex)>>(bar, "_seps");
            Click(bar, Center(separators[^1].Hit));
            await UntilAsync(() => folders.Calls == 1);
            Assert.Equal(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(folders.Path!));
            var popup = Field<BreadcrumbFolderPopup>(bar, "_folderPopup");
            bar.SetPath(@"C:\Changed");
            Assert.True(popup.IsDisposed);
            Assert.True(folders.Token.IsCancellationRequested);
            Assert.Null(Field<BreadcrumbFolderPopup?>(bar, "_folderPopup"));
        });
    }

    [Fact]
    public async Task WindowsThisPcSourceEnumeratesOnStaAwayFromCallerAndHonorsCancellation()
    {
        int caller = Environment.CurrentManagedThreadId;
        var progress = new CaptureProgress();
        await new ThisPcFolderSource().LoadAsync(ThisPcFolderSource.RootPath, progress, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotEmpty(progress.Last);
        Assert.NotEqual(caller, progress.Thread);
        Assert.Equal(ApartmentState.STA, progress.Apartment);
        Assert.All(progress.Last, item => Assert.True(Path.IsPathFullyQualified(item.FullPath)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ThisPcFolderSource().LoadAsync(ThisPcFolderSource.RootPath, progress, cancellation.Token));
    }

    private sealed class ImmediateSource : IBreadcrumbFolderSource
    {
        internal int Calls;
        internal string? Path;
        internal CancellationToken Token;
        public Task LoadAsync(string path, IProgress<BreadcrumbFolderBatch> progress, CancellationToken cancellationToken)
        {
            Calls++;
            Path = path;
            Token = cancellationToken;
            progress.Report(new([new("Destination", @"C:\Destination")]));
            return Task.CompletedTask;
        }
    }

    private sealed class CaptureProgress : IProgress<BreadcrumbFolderBatch>
    {
        internal BreadcrumbFolder[] Last = [];
        internal int Thread;
        internal ApartmentState Apartment;
        public void Report(BreadcrumbFolderBatch value)
        {
            Last = value.Folders;
            Thread = Environment.CurrentManagedThreadId;
            Apartment = System.Threading.Thread.CurrentThread.GetApartmentState();
        }
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
    private static T Field<T>(PathBar bar, string name) => (T)typeof(PathBar).GetField(name, Instance)!.GetValue(bar)!;
    private static object? Invoke(object control, string name, params object[] args) =>
        control.GetType().GetMethod(name, Instance)!.Invoke(control, args);
    private static void Click(PathBar bar, Point point) =>
        Invoke(bar, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));
    private static Point Center(Rectangle rectangle) => new(rectangle.Left + rectangle.Width / 2, rectangle.Top + rectangle.Height / 2);
    private static Bitmap Paint(PathBar bar)
    {
        var bitmap = new Bitmap(bar.Width, bar.Height);
        bar.DrawToBitmap(bitmap, bar.ClientRectangle);
        return bitmap;
    }
}

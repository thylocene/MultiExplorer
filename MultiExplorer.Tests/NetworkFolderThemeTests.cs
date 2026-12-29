using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class NetworkFolderThemeTests
{
    [Theory]
    [InlineData(ApplicationTheme.Dark, 4u)]
    [InlineData(ApplicationTheme.Dark, 6u)]
    [InlineData(ApplicationTheme.Light, 4u)]
    [InlineData(ApplicationTheme.Light, 6u)]
    public async Task NetworkFolder_PaintsApplicationBackground(ApplicationTheme theme, uint viewMode)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            ThemeManager.SetCurrent(theme);
            try
            {
                using var host = new ExplorerHost(ShellWebNavigation.NetworkFolder)
                {
                    Dock = DockStyle.Fill,
                };
                form.Controls.Add(host);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                host.InitialNavigationCompleted += (_, _) => ready.TrySetResult();
                host.LaunchExplorer();
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
                var thread = (BrowserThread)typeof(ExplorerHost).GetField("_browserThread",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
                host.SetViewMode(viewMode);
                host.ApplyTheme();
                // DirectUI finishes its deferred layout and theme paints at a
                // time that depends on machine load and network discovery. Its
                // colour getters can report the palette without painting it, so
                // keep checking the rendered pixels until they settle. A view
                // that never reaches the palette still fails at the deadline.
                var deadline = System.Diagnostics.Stopwatch.StartNew();
                while (true)
                {
                    await Task.Delay(250);
                    try
                    {
                        await thread.InvokeAsync(() => AssertRenderedPalette(thread, theme, viewMode));
                        break;
                    }
                    catch (Xunit.Sdk.XunitException) when (deadline.Elapsed < TimeSpan.FromSeconds(10)) { }
                }
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    private static void AssertRenderedPalette(BrowserThread thread, ApplicationTheme theme, uint viewMode)
    {
        IntPtr defView = Find(thread.Handle, "SHELLDLL_DefView");
        IntPtr view = Find(defView, "DirectUIHWND");
        Assert.NotEqual(IntPtr.Zero, view);
        NativeMethods.GetClientRect(view, out var bounds);
        using var image = new Bitmap(bounds.Right, bounds.Bottom);
        using (Graphics graphics = Graphics.FromImage(image))
        {
            IntPtr dc = graphics.GetHdc();
            try { Assert.True(PrintWindow(view, dc, 3)); }
            finally { graphics.ReleaseHdc(dc); }
        }
        string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_NETWORK_THEME_CAPTURES");
        if (!string.IsNullOrEmpty(captures))
            image.Save(Path.Combine(captures, $"Network-{theme}-{viewMode}.png"));
        var colors = new Dictionary<int, int>();
        for (int y = 0; y < image.Height; y += 4)
            for (int x = 0; x < image.Width; x += 4)
            {
                int color = image.GetPixel(x, y).ToArgb();
                colors[color] = colors.GetValueOrDefault(color) + 1;
            }
        int canvas = colors.MaxBy(pair => pair.Value).Key;
        Assert.Equal(ThemeManager.Window.ToArgb(), canvas);

        Rectangle[] columns = NativeDetailsSeparatorHook.ReadHeaderColumns(view, out Rectangle viewport);
        Assert.NotEmpty(columns);
        int headerBottom = columns.Max(column => column.Bottom);
        Rectangle header = Rectangle.FromLTRB(0, 0, viewport.Right, headerBottom);
        Assert.Equal(ThemeManager.Surface.ToArgb(), DominantColor(image, header));
        // The space after the last column has no label/custom draw
        // notification but must share the same header surface.
        int trailingLeft = columns.Max(column => column.Right);
        if (trailingLeft + 8 < viewport.Right)
            Assert.Equal(ThemeManager.Surface.ToArgb(), DominantColor(image,
                Rectangle.FromLTRB(trailingLeft + 2, 1, viewport.Right - 2, headerBottom - 1)));

        IntPtr tree = Find(thread.Handle, "SysTreeView32");
        if (tree != IntPtr.Zero && NativeMethods.IsWindowVisible(tree))
        {
            using var navigation = Capture(tree);
            if (!string.IsNullOrEmpty(captures))
                navigation.Save(Path.Combine(captures, $"Navigation-{theme}-{viewMode}.png"));
            Assert.Equal(ThemeManager.NavigationPane.ToArgb(),
                DominantColor(navigation, new Rectangle(Point.Empty, navigation.Size)));
        }
    }

    [Theory]
    [InlineData(4u)]
    [InlineData(6u)]
    public async Task NativePainting_PreservesNativeTextAndIconPixels(uint viewMode)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.NetworkForeground.");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "Network foreground sample.txt"), "sample");
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "Second foreground sample.txt"), "sample");
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                try
                {
                    using var host = new ExplorerHost(folder.FullName) { Dock = DockStyle.Fill };
                    form.Controls.Add(host);
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    host.InitialNavigationCompleted += (_, _) => ready.TrySetResult();
                    host.LaunchExplorer();
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    host.SetViewMode(viewMode);
                    await Task.Delay(600);
                    const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                    var thread = (BrowserThread)typeof(ExplorerHost).GetField("_browserThread", fields)!.GetValue(host)!;
                    await thread.InvokeAsync(() =>
                    {
                        IntPtr view = Find(Find(thread.Handle, "SHELLDLL_DefView"), "DirectUIHWND");
                        Assert.NotEqual(IntPtr.Zero, view);
                        FieldInfo managed = typeof(ExplorerHost).GetField("_managedFileListActive", fields)!;
                        int previous = (int)managed.GetValue(host)!;
                        // Compare the same local content with and without the
                        // native canvas correction. No network discovery needed.
                        managed.SetValue(host, 1);
                        try
                        {
                            using var before = Capture(view);
                            managed.SetValue(host, 0);
                            using var after = Capture(view);
                            string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_NETWORK_THEME_CAPTURES");
                            if (!string.IsNullOrEmpty(captures))
                            {
                                before.Save(Path.Combine(captures, $"Foreground-{viewMode}-before.png"));
                                after.Save(Path.Combine(captures, $"Foreground-{viewMode}-after.png"));
                            }
                            int foreground = 0, changed = 0;
                            for (int y = 0; y < before.Height; y++)
                                for (int x = 0; x < before.Width; x++)
                                {
                                    Color pixel = before.GetPixel(x, y);
                                    if (pixel.R < 220 || pixel.G < 220 || pixel.B < 220) continue;
                                    foreground++;
                                    if (pixel.ToArgb() != after.GetPixel(x, y).ToArgb()) changed++;
                                }
                            Assert.True(foreground > 30, "The native view did not render its file labels.");
                            Assert.Equal(0, changed);
                        }
                        finally { managed.SetValue(host, previous); }
                    });
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    private static Bitmap Capture(IntPtr window)
    {
        Assert.True(NativeMethods.GetClientRect(window, out var bounds));
        var image = new Bitmap(bounds.Right, bounds.Bottom);
        try
        {
            using var graphics = Graphics.FromImage(image);
            IntPtr dc = graphics.GetHdc();
            try { Assert.True(PrintWindow(window, dc, 3)); }
            finally { graphics.ReleaseHdc(dc); }
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    [Theory]
    [InlineData(25, false)]
    [InlineData(32, false)]
    [InlineData(25, true)]
    [InlineData(32, true)]
    public void NativeCanvas_CorrectsBackgroundAndPreservesOtherColoursAcrossResizes(int nativeShade, bool header)
    {
        using var drawing = new NativeNetworkBackgroundDrawing();
        Size[] sizes = header
            ? [new(160, 21), new(240, 32), new(320, 42), new(400, 52), new(160, 21)]
            : [new(160, 100), new(240, 150), new(400, 250), new(160, 100)];
        foreach (Size size in sizes)
        {
            using var image = new Bitmap(size.Width, size.Height);
            using var graphics = Graphics.FromImage(image);
            Color background = header ? Color.FromArgb(40, 47, 57) : Color.FromArgb(30, 35, 43);
            IntPtr dc = graphics.GetHdc();
            try
            {
                // Match the real paint path: populate the native HDC before
                // reading it. Graphics.GetHdc on a GDI+ bitmap is write-only.
                Fill(dc, new Rectangle(Point.Empty, size), Color.FromArgb(nativeShade, nativeShade, nativeShade));
                Fill(dc, new Rectangle(10, 10, 20, 20), Color.White);
                Fill(dc, new Rectangle(40, 10, 20, 20), Color.CornflowerBlue);
                drawing.Paint(dc, size, background, normalizePixels: header);
            }
            finally { graphics.ReleaseHdc(dc); }
            Assert.Equal(background.ToArgb(), image.GetPixel(size.Width / 2, size.Height - 10).ToArgb());
            Assert.Equal(Color.White.ToArgb(), image.GetPixel(15, 15).ToArgb());
            Assert.Equal(Color.CornflowerBlue.ToArgb(), image.GetPixel(45, 15).ToArgb());
        }
    }

    private static int DominantColor(Bitmap image, Rectangle bounds)
    {
        var colors = new Dictionary<int, int>();
        bounds.Intersect(new Rectangle(Point.Empty, image.Size));
        for (int y = bounds.Top; y < bounds.Bottom; y += 2)
            for (int x = bounds.Left; x < bounds.Right; x += 2)
            {
                int color = image.GetPixel(x, y).ToArgb();
                colors[color] = colors.GetValueOrDefault(color) + 1;
            }
        return colors.MaxBy(pair => pair.Value).Key;
    }

    private static void Fill(IntPtr dc, Rectangle rectangle, Color color)
    {
        IntPtr brush = CreateSolidBrush((uint)(color.R | (color.G << 8) | (color.B << 16)));
        Assert.NotEqual(IntPtr.Zero, brush);
        try
        {
            var bounds = new NativeMethods.RECT
            {
                Left = rectangle.Left, Top = rectangle.Top,
                Right = rectangle.Right, Bottom = rectangle.Bottom,
            };
            Assert.NotEqual(0, FillRect(dc, ref bounds, brush));
        }
        finally { DeleteObject(brush); }
    }

    private static IntPtr Find(IntPtr root, string wanted)
    {
        IntPtr found = IntPtr.Zero;
        NativeMethods.EnumChildWindows(root, (window, _) =>
        {
            var name = new StringBuilder(64);
            NativeMethods.GetClassName(window, name, name.Capacity);
            if (name.ToString() != wanted) return true;
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr dc, ref NativeMethods.RECT rectangle, IntPtr brush);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr value);
}

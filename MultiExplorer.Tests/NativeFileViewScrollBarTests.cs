using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class NativeFileViewScrollBarTests
{
    private const uint FvmIcon = 1;
    private const uint FvmList = 3;
    private const uint FvmTile = 6;

    [Theory]
    [InlineData(FvmIcon, 96)]
    [InlineData(FvmList, 16)]
    [InlineData(FvmTile, 48)]
    public async Task DarkNativeFileView_ScrollBarUsesSharedFaceAndFollowsScrolling(uint viewMode, int iconSize)
    {
        await RunWithOverflowingFolderAsync(ApplicationTheme.Dark, viewMode, iconSize, async (form, thread, scrollBar) =>
        {
            ScrollState before = default;
            await thread.InvokeAsync(() => before = ReadState(scrollBar));
            AssertSharedFace(form, before);
            // The face is HTTRANSPARENT: clicks and drags reach the native control.
            await thread.InvokeAsync(() =>
            {
                Point center = new(before.ScreenBounds.Left + before.ScreenBounds.Width / 2,
                    before.ScreenBounds.Top + before.ScreenBounds.Height / 2);
                Assert.Equal(scrollBar, WindowFromPoint(center));
            });

            // Scroll through the native control, exactly as a click on the
            // track does, and check the face follows the native thumb.
            await thread.InvokeAsync(() =>
            {
                IntPtr owner = NativeMethods.GetParent(scrollBar);
                NativeMethods.SendMessageI(owner, before.Vertical ? 0x0115u : 0x0114u, (IntPtr)3 /* SB_PAGEDOWN */, scrollBar);
                NativeMethods.SendMessageI(owner, before.Vertical ? 0x0115u : 0x0114u, (IntPtr)3, scrollBar);
            });
            await Task.Delay(400);
            ScrollState after = default;
            await thread.InvokeAsync(() => after = ReadState(scrollBar));
            Assert.True(after.ThumbStart > before.ThumbStart,
                $"The native thumb did not move ({before.ThumbStart} -> {after.ThumbStart}).");
            AssertSharedFace(form, after);
        });
    }

    [Fact]
    public async Task LightNativeFileView_LeavesNativeScrollBarUncovered()
    {
        await RunWithOverflowingFolderAsync(ApplicationTheme.Light, FvmIcon, 96, async (form, thread, scrollBar) =>
        {
            ScrollState state = default;
            await thread.InvokeAsync(() => state = ReadState(scrollBar));
            using Bitmap image = CaptureForm(form);
            Rectangle bar = ToFormClient(form, state.ScreenBounds);
            // The dark face's track colour must not appear in the light theme.
            Assert.NotEqual(ThemeManager.Surface.ToArgb() & 0xFFFFFF,
                Dominant(image, bar) & 0xFFFFFF);
            await thread.InvokeAsync(() => Assert.False(HasVisibleSurface(scrollBar)));
        });
    }

    private static void AssertSharedFace(Form form, ScrollState state)
    {
        using Bitmap image = CaptureForm(form);
        Rectangle bar = ToFormClient(form, state.ScreenBounds);
        string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_SCROLLBAR_CAPTURES");
        if (!string.IsNullOrEmpty(captures))
            image.Save(Path.Combine(captures, $"FileViewScrollBar-{state.Vertical}-{state.ThumbStart}.png"));

        int surface = ThemeManager.Surface.ToArgb();
        int thumb = Color.FromArgb(160, 160, 160).ToArgb();
        int nativeTrack = Color.FromArgb(0x17, 0x17, 0x17).ToArgb();
        int along(int offset) => state.Vertical ? bar.Top + offset : bar.Left + offset;
        int across = state.Vertical ? bar.Left + bar.Width / 2 : bar.Top + bar.Height / 2;
        Color at(int offset) => state.Vertical
            ? image.GetPixel(across, along(offset)) : image.GetPixel(along(offset), across);

        // Track: the shared Surface colour, not the Shell's own dark track.
        Rectangle track = state.Vertical
            ? Rectangle.FromLTRB(bar.Left, along(state.ThumbEnd + 4), bar.Right, bar.Bottom - state.ButtonSize)
            : Rectangle.FromLTRB(along(state.ThumbEnd + 4), bar.Top, bar.Right - state.ButtonSize, bar.Bottom);
        if (track.Width > 2 && track.Height > 2)
            Assert.Equal(surface, Dominant(image, track));
        Assert.Equal(surface, image.GetPixel(state.Vertical ? bar.Left + 1 : bar.Left + 2,
            state.Vertical ? bar.Top + 2 : bar.Top + 1).ToArgb());
        Assert.DoesNotContain(nativeTrack, Pixels(image, bar));

        // Thumb: drawn where the native control reports its thumb.
        int middle = (state.ThumbStart + state.ThumbEnd) / 2;
        Assert.Equal(thumb, at(middle).ToArgb());
    }

    private static async Task RunWithOverflowingFolderAsync(ApplicationTheme theme, uint viewMode, int iconSize,
        Func<Form, BrowserThread, IntPtr, Task> check)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.FileViewScrollBar.");
        try
        {
            for (int index = 0; index < 400; index++)
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, $"Sample {index:000}.txt"), "x");
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                ThemeManager.SetCurrent(theme);
                try
                {
                    // Keep the form on screen so DWM composes real pixels.
                    form.Location = new Point(0, 0);
                    form.TopMost = true;
                    form.ClientSize = new Size(700, 450);
                    using var host = new ExplorerHost(folder.FullName) { Dock = DockStyle.Fill };
                    form.Controls.Add(host);
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    host.InitialNavigationCompleted += (_, _) => ready.TrySetResult();
                    host.LaunchExplorer();
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    host.SetViewModeAndIconSize(viewMode, iconSize);
                    host.ApplyTheme();
                    await Task.Delay(800);
                    var thread = (BrowserThread)typeof(ExplorerHost).GetField("_browserThread",
                        BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
                    IntPtr scrollBar = IntPtr.Zero;
                    await thread.InvokeAsync(() => scrollBar = FindVisibleScrollBar(thread.Handle));
                    Assert.NotEqual(IntPtr.Zero, scrollBar);
                    await check(form, thread, scrollBar);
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

    private static IntPtr FindVisibleScrollBar(IntPtr root)
    {
        IntPtr view = Find(Find(root, "SHELLDLL_DefView"), "DirectUIHWND");
        IntPtr found = IntPtr.Zero;
        NativeMethods.EnumChildWindows(view, (window, _) =>
        {
            if (ClassName(window) != "ScrollBar" || !NativeMethods.IsWindowVisible(window)) return true;
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static bool HasVisibleSurface(IntPtr scrollBar)
    {
        bool visible = false;
        NativeMethods.EnumChildWindows(NativeMethods.GetParent(scrollBar), (window, _) =>
        {
            if (Control.FromHandle(window) is { Name: "fileViewScrollBarTheme", Visible: true }) visible = true;
            return !visible;
        }, IntPtr.Zero);
        return visible;
    }

    private static ScrollState ReadState(IntPtr scrollBar)
    {
        var info = new ScrollBarInfo { Size = (uint)Marshal.SizeOf<ScrollBarInfo>() };
        Assert.True(GetScrollBarInfo(scrollBar, -4, ref info));
        Assert.True(GetWindowRect(scrollBar, out var bounds));
        bool vertical = (GetWindowLongPtr(scrollBar, -16).ToInt64() & 1) != 0;
        return new ScrollState(Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom),
            vertical, info.LineButton, info.ThumbTop, info.ThumbBottom);
    }

    private static Rectangle ToFormClient(Form form, Rectangle screen) =>
        new(form.PointToClient(screen.Location), screen.Size);

    private static Bitmap CaptureForm(Form form)
    {
        var image = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
        using var graphics = Graphics.FromImage(image);
        Point origin = form.PointToScreen(Point.Empty);
        graphics.CopyFromScreen(origin, Point.Empty, image.Size);
        return image;
    }

    private static int Dominant(Bitmap image, Rectangle bounds) =>
        Pixels(image, bounds).GroupBy(color => color).MaxBy(group => group.Count())!.Key;

    private static List<int> Pixels(Bitmap image, Rectangle bounds)
    {
        bounds.Intersect(new Rectangle(Point.Empty, image.Size));
        var colors = new List<int>(bounds.Width * bounds.Height);
        for (int y = bounds.Top; y < bounds.Bottom; y++)
            for (int x = bounds.Left; x < bounds.Right; x++)
                colors.Add(image.GetPixel(x, y).ToArgb());
        return colors;
    }

    private static IntPtr Find(IntPtr root, string wanted)
    {
        IntPtr found = IntPtr.Zero;
        NativeMethods.EnumChildWindows(root, (window, _) =>
        {
            if (ClassName(window) != wanted) return true;
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static string ClassName(IntPtr window)
    {
        var name = new StringBuilder(64);
        NativeMethods.GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private readonly record struct ScrollState(Rectangle ScreenBounds, bool Vertical,
        int ButtonSize, int ThumbStart, int ThumbEnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScrollBarInfo
    {
        internal uint Size;
        internal NativeMethods.RECT Bounds;
        internal int LineButton, ThumbTop, ThumbBottom, Reserved;
        internal uint State, TopArrowState, TopPageState, ThumbState, BottomPageState, BottomArrowState;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetScrollBarInfo(IntPtr window, int objectId, ref ScrollBarInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeMethods.RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
}

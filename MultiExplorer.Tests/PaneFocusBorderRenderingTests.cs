using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class PaneFocusBorderRenderingTests
{
    [Theory]
    [InlineData(false, false, 1F)]
    [InlineData(false, true, 1F)]
    [InlineData(true, false, 1F)]
    [InlineData(true, true, 1F)]
    [InlineData(false, false, 1.5F)]
    [InlineData(false, true, 1.5F)]
    [InlineData(true, false, 1.5F)]
    [InlineData(true, true, 1.5F)]
    [InlineData(false, false, 2F)]
    [InlineData(false, true, 2F)]
    [InlineData(true, false, 2F)]
    [InlineData(true, true, 2F)]
    [InlineData(false, false, 2.5F)]
    [InlineData(false, true, 2.5F)]
    [InlineData(true, false, 2.5F)]
    [InlineData(true, true, 2.5F)]
    public Task ResizingActivePane_PaintsAThinRoundedOutlineAroundThePane(bool dark, bool rightPane, float scale) =>
        OnStaAsync(() =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var pane = new PanelView { Size = new Size(500, 320) };
                pane.SetFocusBorderEdge(rightPane ? PaneDividerEdge.Left : PaneDividerEdge.Right);
                pane.Scale(new SizeF(scale, scale));
                pane.CreateControl();
                pane.ApplyTheme();
                pane.SetFocusIndicator(true);

                foreach (int width in new[] { 700, 450, 650, 500 })
                {
                    // Capture the parent paint while child layout is pending,
                    // which is when its newly exposed edges become visible.
                    pane.SuspendLayout();
                    try
                    {
                        pane.Width = (int)(width * scale);
                        AssertBackground(pane, rightPane, focused: true);
                    }
                    finally { pane.ResumeLayout(performLayout: true); }
                }

                pane.SetFocusIndicator(false);
                AssertBackground(pane, rightPane, focused: false);
                pane.SetFocusIndicator(true);
                AssertBackground(pane, rightPane, focused: true);

                // Applying a different theme must keep the canvas neutral.
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Light : ApplicationTheme.Dark);
                pane.ApplyTheme();
                AssertBackground(pane, rightPane, focused: true);
                Assert.Equal(ThemeManager.Window, pane.BackColor);
            }
            finally { ThemeManager.SetCurrent(previous); }
        });

    private static void AssertBackground(PanelView pane, bool rightPane, bool focused)
    {
        using var bitmap = new Bitmap(pane.ClientSize.Width, pane.ClientSize.Height);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Magenta);
            IntPtr dc = graphics.GetHdc();
            try
            {
                // Ask the actual HWND to paint its client background without
                // child HWNDs covering the pixels under investigation.
                NativeMethods.SendMessageI(pane.Handle, 0x0318 /* WM_PRINTCLIENT */, dc,
                    (IntPtr)(0x0004 /* PRF_CLIENT */ | 0x0008 /* PRF_ERASEBKGND */));
            }
            finally { graphics.ReleaseHdc(dc); }
        }

        var tabs = (TabBar)typeof(PanelView).GetField("_tabBar",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane)!;
        int top = Math.Clamp(tabs.Bottom, 0, pane.ClientSize.Height);
        Padding padding = pane.Padding;
        // Only the divider side has just the inner margin.
        int margin = rightPane ? padding.Left : padding.Right;
        Assert.True(margin > 0);
        var outer = new Padding(padding.Left - margin, padding.Top - margin,
            padding.Right - margin, padding.Bottom - margin);
        // The outer sides keep extra space between the window edge and the outline:
        // top, left and bottom for the left pane; top, right and bottom for the right.
        Assert.True(outer.Top > 0);
        Assert.True(outer.Bottom > 0);
        Assert.Equal(rightPane, outer.Right > 0);
        Assert.Equal(!rightPane, outer.Left > 0);
        int width = bitmap.Width, height = bitmap.Height;
        int left = outer.Left, right = width - 1 - outer.Right, bottom = height - 1 - outer.Bottom;
        int outlineTop = outer.Top;

        // Edge midpoints carry the rounded outline only while the pane is active.
        (int X, int Y)[] edges = [(left, height / 2), (right, height / 2),
            (width / 2, outlineTop), (width / 2, bottom)];
        foreach ((int x, int y) in edges)
        {
            Color actual = bitmap.GetPixel(x, y);
            // Antialiasing softens the 1px line, so compare it with the surface it sits on.
            Color surface = y == outlineTop ? ThemeManager.NavigationSurface : ThemeManager.Window;
            bool outline = Distance(actual, ThemeManager.ActivePaneBorder) < Distance(actual, surface);
            Assert.True(outline == focused,
                $"{(rightPane ? "Right" : "Left")} pane ({width}px), focused={focused}: "
                + $"edge pixel ({x},{y}) was {actual}.");
        }

        // The outline is thin: the rest of the margin keeps the pane surfaces.
        // Sample rows clear of the rounded corners.
        foreach (int y in new[] { top + 1, (top + height) / 2, bottom - margin * 4 })
        {
            for (int x = 2; x < margin; x++)
            {
                Assert.Equal(ThemeManager.Window.ToArgb(), bitmap.GetPixel(left + x, y).ToArgb());
                Assert.Equal(ThemeManager.Window.ToArgb(), bitmap.GetPixel(right - x, y).ToArgb());
            }
            // Outside the outline, the outer margin shows the window surface.
            if (outer.Left > 0)
                Assert.Equal(ThemeManager.NavigationSurface.ToArgb(), bitmap.GetPixel(0, y).ToArgb());
            if (outer.Right > 0)
                Assert.Equal(ThemeManager.NavigationSurface.ToArgb(), bitmap.GetPixel(width - 1, y).ToArgb());
        }
        Assert.Equal(ThemeManager.NavigationSurface.ToArgb(), bitmap.GetPixel(width / 2, height - 1).ToArgb());
        // Rounded corners leave the corner pixels unpainted.
        // The top margin sits above the outline.
        Assert.Equal(ThemeManager.NavigationSurface.ToArgb(), bitmap.GetPixel(width / 2, 0).ToArgb());
        Assert.Equal(ThemeManager.NavigationSurface.ToArgb(), bitmap.GetPixel(left, outlineTop).ToArgb());
        Assert.Equal(ThemeManager.NavigationSurface.ToArgb(), bitmap.GetPixel(right, outlineTop).ToArgb());
        Assert.Equal(ThemeManager.NavigationSurface.ToArgb(), bitmap.GetPixel(width / 2, top - 1).ToArgb());
        Assert.Equal(ThemeManager.Window.ToArgb(), bitmap.GetPixel(left, bottom).ToArgb());
    }
    private static int Distance(Color a, Color b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
    private static Task OnStaAsync(Action action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completed.TrySetResult(); }
            catch (Exception ex) { completed.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ThemeManagerTests
{
    [Fact]
    public async Task NativeTheme_DoesNotSendMessagesToAnotherWindowThread()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var browser = new BrowserThread(form.Handle, 200, 200,
                initiallyVisible: false);
            TreeView? tree = null;
            ThemeMessageObserver? observer = null;
            try
            {
                await browser.InvokeAsync(() =>
                {
                    tree = new TreeView();
                    NativeMethods.SetParent(tree.Handle, browser.Handle);
                    observer = new ThemeMessageObserver(tree.Handle);
                });

                // A cold Shell thread may still be loading its namespace here.
                // The main window's theme pass must not synchronously enter it.
                ThemeManager.ApplyNativeWindow(form.Handle);
                ThemeManager.ApplyNativeWindow(browser.Handle);
                Assert.Equal(0, observer!.MessageCount);

                await browser.InvokeAsync(() =>
                    ThemeManager.ApplyNativeWindow(browser.Handle));
                Assert.True(observer.MessageCount > 0);
                int count = observer.MessageCount;
                await browser.InvokeAsync(() =>
                    ThemeManager.ApplyNativeWindow(browser.Handle));
                Assert.Equal(count, observer.MessageCount);
            }
            finally
            {
                await browser.InvokeAsync(() =>
                {
                    observer?.ReleaseHandle();
                    tree?.Dispose();
                });
            }
        });
    }

    [Theory]
    [InlineData(ApplicationTheme.Light)]
    [InlineData(ApplicationTheme.Dark)]
    public void ActiveTabPalette_KeepsTabsAndSelectionsReadable(ApplicationTheme theme)
    {
        ApplicationTheme previous = ThemeManager.Current;
        try
        {
            ThemeManager.SetCurrent(theme);
            Assert.True(Contrast(ThemeManager.ActiveTabText, ThemeManager.ActiveTabBackground) >= 7);
            Assert.Equal(ThemeManager.Text, ThemeManager.ActiveTabText);
            Assert.NotEqual(ThemeManager.ActiveSelection, ThemeManager.InactiveSelection);
            Assert.True(Contrast(ThemeManager.ActiveSelectionText, ThemeManager.ActiveSelection) >= 7);
            Assert.True(Contrast(ThemeManager.InactiveSelectionText, ThemeManager.InactiveSelection) >= 7);
            Assert.True(Contrast(ThemeManager.MutedText, ThemeManager.Window) >= 4.5);
        }
        finally { ThemeManager.SetCurrent(previous); }
    }

    private static double Contrast(Color first, Color second)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255d;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        static double Luminance(Color color) =>
            .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    [Fact]
    public void NativeThemeMarker_SuppressesSameThemeButAllowsThemeChange()
    {
        IntPtr window = NativeMethods.CreateWindowExW(0, "STATIC", null, 0,
            0, 0, 10, 10, IntPtr.Zero, IntPtr.Zero,
            NativeMethods.GetModuleHandleW(null), IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, window);

        try
        {
            Assert.True(ThemeManager.MarkNativeThemeIfChanged(window, dark: true));
            Assert.False(ThemeManager.MarkNativeThemeIfChanged(window, dark: true));
            Assert.True(ThemeManager.MarkNativeThemeIfChanged(window, dark: false));
            Assert.False(ThemeManager.MarkNativeThemeIfChanged(window, dark: false));
        }
        finally
        {
            NativeMethods.DestroyWindow(window);
        }
    }

    [Fact]
    public async Task ReapplyingThemeInvalidatesTheRootOnceWithoutRepeatingChildInvalidation()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            using var root = new Panel();
            using var child = new Panel();
            using var grandchild = new Panel();
            root.Controls.Add(child);
            child.Controls.Add(grandchild);
            owner.Controls.Add(root);
            _ = grandchild.Handle;
            ThemeManager.ApplyTo(root);
            int rootInvalidations = 0, childInvalidations = 0;
            root.Invalidated += (_, _) => rootInvalidations++;
            child.Invalidated += (_, _) => childInvalidations++;
            grandchild.Invalidated += (_, _) => childInvalidations++;
            ThemeManager.ApplyTo(root);
            Assert.Equal(1, rootInvalidations);
            Assert.Equal(0, childInvalidations);
            Assert.Equal(ThemeManager.Background, grandchild.BackColor);
            Assert.Equal(ThemeManager.Text, grandchild.ForeColor);
            return Task.CompletedTask;
        });
    }

    private sealed class ThemeMessageObserver : NativeWindow
    {
        private int _messageCount;
        internal int MessageCount => Volatile.Read(ref _messageCount);

        internal ThemeMessageObserver(IntPtr window) => AssignHandle(window);

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x031A) // WM_THEMECHANGED
                Interlocked.Increment(ref _messageCount);
            base.WndProc(ref m);
        }
    }
}

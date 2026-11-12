using System.Runtime.InteropServices;
using System.Text;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class DarkMenuArrowTests
{
    [Theory]
    [InlineData(96)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(192)]
    [InlineData(240)]
    public async Task DisplayedMenu_UsesCompactEqualRowHeightsWithAndWithoutBitmaps(int dpi)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            IntPtr menu = NativeMethods.CreatePopupMenu();
            List<IntPtr> icons = [];
            try
            {
                Application.EnableVisualStyles();
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                NativeMethods.AppendMenu(menu, 0, 11, "Text only");
                NativeMethods.AppendMenu(menu, 0, 12, "Small extension icon");
                NativeMethods.AppendMenu(menu, 0, 13, "Larger extension icon");
                foreach ((uint position, int size, Color color) in new[]
                    { (1u, 16, Color.Lime), (2u, 20, Color.Cyan) })
                {
                    using var bitmap = new Bitmap(size * dpi / 96, size * dpi / 96);
                    using (Graphics graphics = Graphics.FromImage(bitmap)) graphics.Clear(color);
                    IntPtr icon = bitmap.GetHbitmap();
                    icons.Add(icon);
                    var info = new MenuItemInfo
                    {
                        cbSize = (uint)Marshal.SizeOf<MenuItemInfo>(), fMask = 0x0080, hbmpItem = icon,
                    };
                    Assert.True(SetMenuItemInfo(menu, position, true, ref info));
                }
                using var renderer = new DarkShellMenuRenderer(dpi);
                ThemeManager.SetCurrent(ApplicationTheme.Light);
                using var owner = new MenuOwner(renderer)
                {
                    ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    Location = new(-30000, -30000), ClientSize = new(100, 100),
                };
                using var timer = new System.Windows.Forms.Timer { Interval = 50 };
                Exception? failure = null;
                bool verified = false;
                bool measuringLight = true;
                int nativeHeight = 0;
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    try
                    {
                        IntPtr popup = FindPopup(menu);
                        Assert.NotEqual(IntPtr.Zero, popup);
                        Assert.True(SetWindowPos(popup, IntPtr.Zero, -30000, -30000, 0, 0, 0x0015));
                        if (measuringLight)
                        {
                            for (uint position = 0; position < 3; position++)
                            {
                                Assert.True(GetMenuItemRect(IntPtr.Zero, menu, position, out NativeMethods.RECT row));
                                nativeHeight = Math.Max(nativeHeight, row.Bottom - row.Top);
                            }
                            return;
                        }
                        // Inspect Windows' actual layout: directly calling the renderer's
                        // measurement method misses hbmpItem overriding owner-draw sizing.
                        for (uint position = 0; position < 3; position++)
                        {
                            Assert.True(GetMenuItemRect(IntPtr.Zero, menu, position, out NativeMethods.RECT row));
                            int height = row.Bottom - row.Top;
                            Assert.Equal(Math.Max(20 * dpi / 96,
                                GetSystemMetricsForDpi(15, (uint)dpi)), height);
                            Assert.True(height <= nativeHeight,
                                $"Dark row ({height}px) exceeds the native light row ({nativeHeight}px).");
                            Assert.Contains(position + 11, owner.MeasuredCommands);
                        }
                        // Detached bitmaps must still be drawn, including on re-Apply.
                        Assert.True(GetWindowRect(popup, out NativeMethods.RECT bounds));
                        using var rendered = new Bitmap(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
                        using (Graphics graphics = Graphics.FromImage(rendered))
                        {
                            IntPtr dc = graphics.GetHdc();
                            try { Assert.True(PrintWindow(popup, dc, 2)); }
                            finally { graphics.ReleaseHdc(dc); }
                        }
                        int green = 0, cyan = 0;
                        for (int y = 0; y < rendered.Height; y++)
                        for (int x = 0; x < rendered.Width; x++)
                        {
                            int pixel = rendered.GetPixel(x, y).ToArgb();
                            if (pixel == Color.Lime.ToArgb()) green++;
                            if (pixel == Color.Cyan.ToArgb()) cyan++;
                        }
                        Assert.True(green > 20 && cyan > 20, $"Icons disappeared: green={green}, cyan={cyan}");
                        verified = true;
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { EndMenu(); }
                };
                owner.Shown += (_, _) =>
                {
                    timer.Start();
                    NativeMethods.TrackPopupMenuEx(menu, NativeMethods.TPM_RETURNCMD, 40, 40, owner.Handle, IntPtr.Zero);
                    if (failure is null)
                    {
                        measuringLight = false;
                        ThemeManager.SetCurrent(ApplicationTheme.Dark);
                        renderer.Apply(menu);
                        renderer.Apply(menu);
                        owner.MeasuredCommands.Clear();
                        timer.Start();
                        NativeMethods.TrackPopupMenuEx(menu, NativeMethods.TPM_RETURNCMD, 40, 40, owner.Handle, IntPtr.Zero);
                    }
                    owner.Close();
                };
                Application.Run(owner);
                if (failure is not null) throw failure;
                Assert.True(verified, "The live menu check did not run.");
            }
            catch (Exception ex) { completed.TrySetException(ex); }
            finally
            {
                NativeMethods.DestroyMenu(menu);
                foreach (IntPtr icon in icons) DeleteObject(icon);
                ThemeManager.SetCurrent(previous);
                completed.TrySetResult();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task NativeMenu_OnlyChangedArrowsRepaintAndRemainTransparentToInput()
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            IntPtr menu = NativeMethods.CreatePopupMenu();
            try
            {
                Application.EnableVisualStyles();
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                NativeMethods.AppendMenu(menu, 0, 11, "Alpha");
                AppendSubmenu(menu, "First submenu", 21);
                NativeMethods.AppendMenu(menu, 0, 12, "Bravo");
                AppendSubmenu(menu, "Second submenu", 22);
                NativeMethods.AppendMenu(menu, 0, 13, "Charlie");
                using var renderer = new DarkShellMenuRenderer(96);
                renderer.Apply(menu);
                using var owner = new MenuOwner(renderer)
                {
                    ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    Location = new(-30000, -30000), ClientSize = new(100, 100),
                };
                using var timer = new System.Windows.Forms.Timer { Interval = 50 };
                Exception? failure = null;
                bool verified = false;
                Control[] surfaces = [];
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    try
                    {
                        IntPtr popup = FindPopup(menu);
                        Assert.NotEqual(IntPtr.Zero, popup);
                        Assert.True(SetWindowPos(popup, IntPtr.Zero, -30000, -30000, 0, 0, 0x0015));
                        renderer.AttachSubmenuArrows(popup, menu);
                        var children = new List<Control>();
                        NativeMethods.EnumChildWindows(popup, (window, _) =>
                        {
                            if (Control.FromHandle(window) is { Name: "darkSubmenuArrow" } control)
                                children.Add(control);
                            return true;
                        }, IntPtr.Zero);
                        surfaces = children.OrderBy(surface => surface.Top).ToArray();
                        Assert.Equal(2, surfaces.Length);
                        Assert.NotEqual(0, NativeMethods.GetWindowLong(popup, NativeMethods.GWL_STYLE)
                            & (int)NativeMethods.WS_CLIPCHILDREN);
                        foreach (Control surface in surfaces)
                        {
                            Assert.Equal(popup, NativeMethods.GetParent(surface.Handle));
                            Assert.Equal((IntPtr)(-1), NativeMethods.SendMessageI(surface.Handle, 0x0084, IntPtr.Zero, IntPtr.Zero));
                            Assert.Equal(AccessibleStates.Invisible, surface.AccessibilityObject.State);
                            surface.Update();
                        }
                        int[] invalidations = new int[surfaces.Length];
                        for (int i = 0; i < surfaces.Length; i++)
                        {
                            int index = i;
                            // The popup is offscreen, so count requested paints
                            // rather than Windows' clipped-out WM_PAINT delivery.
                            surfaces[i].Invalidated += (_, _) => invalidations[index]++;
                        }
                        foreach (uint row in new uint[] { 0, 2, 4 })
                        {
                            Assert.True(HiliteMenuItem(owner.Handle, menu, row, 0x0480));
                            for (int movement = 0; movement < 50; movement++)
                            {
                                NativeMethods.SendMessageI(popup, 0x0200, IntPtr.Zero, (IntPtr)(10 | (10 << 16)));
                                NativeMethods.SendMessageI(popup, 0x01E1, IntPtr.Zero, IntPtr.Zero);
                            }
                            Assert.True(HiliteMenuItem(owner.Handle, menu, row, 0x0400));
                        }
                        Assert.Equal([0, 0], invalidations);

                        Assert.True(HiliteMenuItem(owner.Handle, menu, 1, 0x0480));
                        NativeMethods.SendMessageI(popup, 0x01E1, IntPtr.Zero, IntPtr.Zero);
                        Assert.Equal([1, 0], invalidations);
                        using (var bitmap = new Bitmap(surfaces[0].Width, surfaces[0].Height))
                        {
                            surfaces[0].DrawToBitmap(bitmap, surfaces[0].ClientRectangle);
                            Assert.Equal(ThemeManager.Hover.ToArgb(), bitmap.GetPixel(0, 0).ToArgb());
                            Assert.Equal(Color.White.ToArgb(), bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2).ToArgb());
                        }
                        Assert.True(HiliteMenuItem(owner.Handle, menu, 1, 0x0400));
                        NativeMethods.SendMessageI(popup, 0x01E1, IntPtr.Zero, IntPtr.Zero);
                        Assert.Equal([2, 0], invalidations);

                        Assert.True(NativeMethods.DeleteMenu(menu, 3, NativeMethods.MF_BYPOSITION));
                        NativeMethods.SendMessageI(popup, 0x01E1, IntPtr.Zero, IntPtr.Zero);
                        Assert.True(surfaces[1].IsDisposed);
                        verified = true;
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { EndMenu(); }
                };
                owner.Shown += (_, _) =>
                {
                    timer.Start();
                    NativeMethods.TrackPopupMenuEx(menu, NativeMethods.TPM_RETURNCMD,
                        40, 40, owner.Handle, IntPtr.Zero);
                    owner.Close();
                };
                Application.Run(owner);
                if (failure is not null) throw failure;
                Assert.True(verified, "The menu closed before the regression check ran.");
                renderer.Dispose();
                Assert.All(surfaces, surface => Assert.True(surface.IsDisposed));
            }
            catch (Exception ex) { completed.TrySetException(ex); }
            finally
            {
                NativeMethods.DestroyMenu(menu);
                ThemeManager.SetCurrent(previous);
                completed.TrySetResult();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static void AppendSubmenu(IntPtr menu, string label, nuint command)
    {
        IntPtr child = NativeMethods.CreatePopupMenu();
        NativeMethods.AppendMenu(child, 0, command, "Child command");
        NativeMethods.AppendMenu(menu, 0x0010, (nuint)child, label);
    }

    private static IntPtr FindPopup(IntPtr menu)
    {
        IntPtr found = IntPtr.Zero;
        EnumThreadWindows(NativeMethods.GetCurrentThreadId(), (window, _) =>
        {
            var name = new StringBuilder(32);
            NativeMethods.GetClassName(window, name, name.Capacity);
            if (name.ToString() == "#32768" && NativeMethods.SendMessageI(window, 0x01E1,
                    IntPtr.Zero, IntPtr.Zero) == menu)
                found = window;
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private sealed class MenuOwner(DarkShellMenuRenderer renderer) : Form
    {
        internal HashSet<uint> MeasuredCommands { get; } = [];
        protected override bool ShowWithoutActivation => true;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x002C && m.LParam != IntPtr.Zero)
            {
                var measure = Marshal.PtrToStructure<MeasureItemStruct>(m.LParam);
                if (measure.CtlType == 1) MeasuredCommands.Add(measure.itemID);
            }
            if (!renderer.TryHandleMessage(ref m)) base.WndProc(ref m);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MeasureItemStruct
    {
        internal uint CtlType, CtlID, itemID, itemWidth, itemHeight;
        internal nuint itemData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MenuItemInfo
    {
        internal uint cbSize, fMask, fType, fState, wID;
        internal IntPtr hSubMenu, hbmpChecked, hbmpUnchecked;
        internal nuint dwItemData;
        internal IntPtr dwTypeData;
        internal uint cch;
        internal IntPtr hbmpItem;
    }

    private delegate bool EnumThreadWindowCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint threadId, EnumThreadWindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern bool HiliteMenuItem(IntPtr window, IntPtr menu, uint item, uint flags);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")]
    private static extern bool EndMenu();
    [DllImport("user32.dll", EntryPoint = "SetMenuItemInfoW")]
    private static extern bool SetMenuItemInfo(IntPtr menu, uint item, bool byPosition, ref MenuItemInfo info);
    [DllImport("user32.dll")]
    private static extern bool GetMenuItemRect(IntPtr window, IntPtr menu, uint item, out NativeMethods.RECT rect);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeMethods.RECT rect);
    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}

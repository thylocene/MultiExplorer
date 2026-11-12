using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace MultiExplorer.Tests;

/// <summary>
/// Stress reproduction for the unhandled NullReferenceException reported in
/// ListView.WndProc while DirectX rendering is enabled.
/// </summary>
public sealed class Direct3DStressReproTests
{
    [Fact]
    public async Task Direct3D_PopulatedDirectorySurvivesScrollResizeAndClose()
    {
        await RunInStaAsync(() =>
        {
            using var form = new Form
            {
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(50, 50, 900, 600),
            };
            var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.SetDirect3DRendering(true);
            form.Show();

            list.ShowDirectory(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                showHiddenItems: false);

            // Let the async Direct3D init and the directory load finish.
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline
                && (!list.Direct3DRenderingActive || list.VirtualListSize < 100))
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }

            Assert.True(list.Direct3DRenderingActive,
                "Direct3D never became active for the populated directory.");
            Assert.True(list.VirtualListSize >= 100,
                "The directory did not populate.");

            // Scroll through the list in pages.
            for (int step = 0; step < 25; step++)
            {
                NativeMethods.SendMessageI(list.Handle, 0x0115 /*WM_VSCROLL*/,
                    new IntPtr(3 /*SB_PAGEDOWN*/), IntPtr.Zero);
                Application.DoEvents();
                Thread.Sleep(5);
            }

            // Select and focus rows.
            int last = list.VirtualListSize - 1;
            list.Items[last].Selected = true;
            list.Items[last].Focused = true;
            Application.DoEvents();

            // Resize the window while the swap chain is live.
            form.Size = new Size(600, 400);
            Application.DoEvents();
            Thread.Sleep(20);
            form.Size = new Size(1000, 700);
            Application.DoEvents();
            Thread.Sleep(20);

            // Minimize/restore.
            form.WindowState = FormWindowState.Minimized;
            Application.DoEvents();
            Thread.Sleep(50);
            form.WindowState = FormWindowState.Normal;
            Application.DoEvents();
            Thread.Sleep(50);

            // Scroll back up.
            for (int step = 0; step < 5; step++)
            {
                NativeMethods.SendMessageI(list.Handle, 0x0115 /*WM_VSCROLL*/,
                    new IntPtr(2 /*SB_PAGEUP*/), IntPtr.Zero);
                Application.DoEvents();
                Thread.Sleep(5);
            }

            // Dispose while DirectX is still active.
            form.Close();
            Application.DoEvents();
        });
    }

    /// <summary>
    /// Mirrors the real application: item checkboxes force non-virtual mode, and the
    /// DirectX setting is toggled at runtime on an already populated, displayed list,
    /// followed by mouse clicks, focus changes, rename and navigation.
    /// </summary>
    [Fact]
    public async Task Direct3D_RuntimeToggleOnCheckBoxListSurvivesMouseInteraction()
    {
        await RunInStaAsync(() =>
        {
            using var form = new Form
            {
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(50, 50, 900, 600),
            };
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);

            // The real app enables item checkboxes, which forces non-virtual mode.
            list.ApplyShellDisplaySettings(
                compactMode: false,
                showItemCheckBoxes: true,
                showFileExtensions: true,
                showHiddenItems: false);

            form.Show();
            list.ShowDirectory(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                showHiddenItems: false);

            PumpUntil(() => list.Items.Count >= 100, TimeSpan.FromSeconds(30));
            Assert.True(list.Items.Count >= 100, "The directory did not populate.");
            Assert.False(list.VirtualMode, "Checkboxes should force non-virtual mode.");

            // The user's sequence: enable DirectX on a live, populated list.
            list.SetDirect3DRendering(true);
            PumpUntil(() => list.Direct3DRenderingActive, TimeSpan.FromSeconds(15));
            Assert.True(list.Direct3DRenderingActive, "Direct3D never became active.");
            Application.DoEvents();

            // Mouse interaction: move, click on a row, on the checkbox area,
            // on empty space, and a double-click.
            PostMouseMessage(list, 0x0200 /*WM_MOUSEMOVE*/, 100, 30);
            PostMouseMessage(list, 0x0201 /*WM_LBUTTONDOWN*/, 100, 30, 0x0001 /*MK_LBUTTON*/);
            PostMouseMessage(list, 0x0202 /*WM_LBUTTONUP*/, 100, 30, 0x0000);
            Application.DoEvents();

            PostMouseMessage(list, 0x0201 /*WM_LBUTTONDOWN*/, 15, 30, 0x0001);
            PostMouseMessage(list, 0x0202 /*WM_LBUTTONUP*/, 15, 30, 0x0000);
            Application.DoEvents();

            PostMouseMessage(list, 0x0201 /*WM_LBUTTONDOWN*/, 100, 450, 0x0001);
            PostMouseMessage(list, 0x0202 /*WM_LBUTTONUP*/, 100, 450, 0x0000);
            Application.DoEvents();

            PostMouseMessage(list, 0x0203 /*WM_LBUTTONDBLCLK*/, 100, 30, 0x0001);
            PostMouseMessage(list, 0x0202 /*WM_LBUTTONUP*/, 100, 30, 0x0000);
            Application.DoEvents();

            // Focus paths (WM_SETFOCUS handler).
            list.Focus();
            Application.DoEvents();

            // Inline rename (suspends and resumes the overlay).
            list.Items[0].Selected = true;
            list.BeginRename();
            Application.DoEvents();
            CancelInlineRename(list);
            Application.DoEvents();

            // Navigate to another folder while DirectX is active.
            list.ShowDirectory(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), showHiddenItems: false);
            PumpUntil(() => list.Items.Count > 0, TimeSpan.FromSeconds(15));
            Application.DoEvents();

            // Toggle DirectX off and back on with interaction in between.
            list.SetDirect3DRendering(false);
            Application.DoEvents();
            list.SetDirect3DRendering(true);
            PumpUntil(() => list.Direct3DRenderingActive, TimeSpan.FromSeconds(15));
            PostMouseMessage(list, 0x0201 /*WM_LBUTTONDOWN*/, 100, 30, 0x0001);
            PostMouseMessage(list, 0x0202 /*WM_LBUTTONUP*/, 100, 30, 0x0000);
            Application.DoEvents();

            form.Close();
            Application.DoEvents();
        });
    }

    /// <summary>
    /// Hammers the focus path the real app exercises after a settings-dialog
    /// session: repopulate (focus cleared) followed by WM_SETFOCUS delivery,
    /// clicks, rename churn and DirectX toggles on a checkbox-configured
    /// (non-virtual) list.
    /// </summary>
    [Fact]
    public async Task Direct3D_FocusChurnAfterRepopulateDoesNotThrow()
    {
        await RunInStaAsync(() =>
        {
            using var form = new Form
            {
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(50, 50, 900, 600),
            };
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ApplyShellDisplaySettings(
                compactMode: false,
                showItemCheckBoxes: true,
                showFileExtensions: true,
                showHiddenItems: false);

            form.Show();
            string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

            list.ShowDirectory(system, showHiddenItems: false);
            PumpUntil(() => list.Items.Count >= 100, TimeSpan.FromSeconds(60));
            Assert.True(list.Items.Count >= 100, "The directory did not populate.");

            list.SetDirect3DRendering(true);
            PumpUntil(() => list.Direct3DRenderingActive, TimeSpan.FromSeconds(20));
            Assert.True(list.Direct3DRenderingActive, "Direct3D never became active.");
            Application.DoEvents();

            for (int round = 0; round < 8; round++)
            {
                // Navigate: repopulate clears the focused item, exactly like the
                // real app after a folder switch.
                list.ShowDirectory(round % 2 == 0 ? desktop : system, showHiddenItems: false);
                PumpUntil(() => list.Items.Count > 0, TimeSpan.FromSeconds(60));
                Application.DoEvents();

                // Focus delivery with no focused item — the WM_SETFOCUS handler
                // touches Items[0] in this state.
                NativeMethods.SendMessageI(list.Handle, 0x0007 /*WM_SETFOCUS*/, IntPtr.Zero, IntPtr.Zero);
                list.Focus();
                Application.DoEvents();

                // Click the first row.
                PostMouseMessage(list, 0x0201 /*WM_LBUTTONDOWN*/, 100, 30, 0x0001);
                PostMouseMessage(list, 0x0202 /*WM_LBUTTONUP*/, 100, 30, 0x0000);
                Application.DoEvents();

                if (round % 3 == 1)
                {
                    list.Items[0].Selected = true;
                    list.BeginRename();
                    Application.DoEvents();
                    CancelInlineRename(list);
                    Application.DoEvents();
                }

                if (round % 4 == 3)
                {
                    list.SetDirect3DRendering(false);
                    Application.DoEvents();
                    list.SetDirect3DRendering(true);
                    PumpUntil(() => list.Direct3DRenderingActive, TimeSpan.FromSeconds(20));
                    Application.DoEvents();
                }

                // Minimize/restore churns activation focus as well.
                if (round % 5 == 4)
                {
                    form.WindowState = FormWindowState.Minimized;
                    Application.DoEvents();
                    form.WindowState = FormWindowState.Normal;
                    Application.DoEvents();
                }
            }

            form.Close();
            Application.DoEvents();
        });
    }

    private static void PostMouseMessage(Control target, int message, int x, int y, int wParam = 0)
    {
        IntPtr lParam = (IntPtr)((y << 16) | (x & 0xFFFF));
        // The native mouse-down handler may enter a tracking loop that waits
        // for mouse-up. Queue both events before pumping instead of blocking
        // inside SendMessage before the test can deliver the release.
        Assert.True(NativeMethods.PostMessageW(target.Handle, (uint)message, (IntPtr)wParam, lParam));
    }

    private static void CancelInlineRename(ManagedDetailsListView list)
    {
        IntPtr edit = NativeMethods.SendMessageI(list.Handle, 0x1018 /*LVM_GETEDITCONTROL*/, IntPtr.Zero, IntPtr.Zero);
        if (edit != IntPtr.Zero)
        {
            NativeMethods.SendMessageI(edit, 0x0100 /*WM_KEYDOWN*/, (IntPtr)0x1B /*VK_ESCAPE*/, IntPtr.Zero);
            NativeMethods.SendMessageI(edit, 0x0101 /*WM_KEYUP*/, (IntPtr)0x1B, IntPtr.Zero);
        }
    }

    private static void PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    private static Task RunInStaAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var completed = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            // WinForms' default ThreadExceptionDialog would pop a modal window
            // on the desktop and hang an automated run, so intercept exceptions
            // here instead — but record them so the test still fails afterwards
            // rather than passing despite an unhandled UI-thread exception.
            var uiExceptions = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
            ThreadExceptionEventHandler record = (_, args) => uiExceptions.Enqueue(args.Exception);
            Application.ThreadException += record;
            try
            {
                action();
                if (!uiExceptions.IsEmpty)
                    throw new AggregateException(
                        "Unhandled UI-thread exception(s) during the stress run.",
                        uiExceptions);
                completed.TrySetResult(true);
            }
            catch (Exception ex)
            {
                completed.TrySetException(ex);
            }
            finally
            {
                Application.ThreadException -= record;
            }
        })
        {
            IsBackground = true,
            Name = "MultiExplorer.Direct3DStressRepro",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task.WaitAsync(TimeSpan.FromMinutes(2));
    }
}

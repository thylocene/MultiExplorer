extern alias OperationHost;
using System.Runtime.InteropServices;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class OperationWindowOrderTests
{
    [Fact]
    public Task FileOperationsUseADifferentWindowIconFromTheMainApplication() =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            using var progress = new Host.OperationProgressForm();
            Assert.NotNull(progress.Icon);
            using Stream mainResource = typeof(MainForm).Assembly.GetManifestResourceStream(
                "MultiExplorer.MultiExplorer-Installer.ico")
                ?? throw new InvalidOperationException("The main application icon is missing.");
            using var mainIcon = new Icon(mainResource);
            using var operationIcon = new Icon(progress.Icon, new Size(32, 32));
            using var mainImage = mainIcon.ToBitmap();
            using var operationImage = operationIcon.ToBitmap();
            int changedPixels = Enumerable.Range(0, Math.Min(mainImage.Width, operationImage.Width))
                .Sum(x => Enumerable.Range(0, Math.Min(mainImage.Height, operationImage.Height))
                    .Count(y => mainImage.GetPixel(x, y) != operationImage.GetPixel(x, y)));
            Assert.True(changedPixels > 100, "File operations must have visibly different taskbar artwork.");
            return Task.CompletedTask;
        });

    [Fact]
    public Task MinimizedProgressCanBeRestoredFromItsTaskbarWindowWhileOperationsContinue() =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            using var progress = new Host.OperationProgressForm { Location = new(-30000, -30000) };
            var placement = new Host.OperationWindowPlacement
            {
                OwnerWindowHandle = owner.Handle.ToInt64(), OwnerProcessId = Environment.ProcessId,
            };
            var first = new Host.FileOperationState
            {
                Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy,
                Status = Host.FileOperationStatus.Running, CreatedUtc = DateTime.UtcNow,
            };
            var second = new Host.FileOperationState
            {
                Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy,
                Status = Host.FileOperationStatus.Running, CreatedUtc = DateTime.UtcNow,
            };
            progress.UpdateOperations([first], placement);
            AssertTaskbarWindow(progress);

            NativeMethods.SendMessageI(progress.Handle, 0x0112 /* WM_SYSCOMMAND */,
                (IntPtr)0xF020 /* SC_MINIMIZE */, IntPtr.Zero);
            Assert.True(NativeMethods.IsIconic(progress.Handle));

            // Polling, new work and a completed operation must leave the user's
            // minimized window available on the taskbar without restoring it.
            progress.UpdateOperations([first, second], placement);
            progress.UpdateOperations([second], placement);
            Assert.True(NativeMethods.IsIconic(progress.Handle));
            AssertTaskbarWindow(progress);

            NativeMethods.ShowWindow(progress.Handle, 9 /* SW_RESTORE */);
            progress.UpdateOperations([second], placement);
            Assert.False(NativeMethods.IsIconic(progress.Handle));
            Assert.Equal(FormWindowState.Normal, progress.WindowState);
            Assert.True(progress.Visible);
            Assert.True(progress.Enabled);
            Assert.False(progress.TopMost);
            AssertAbove(progress.Handle, owner.Handle);
            AssertTaskbarWindow(progress);
            progress.UpdateOperations([], null);
            Assert.False(progress.Visible);
            return Task.CompletedTask;
        });

    [Fact]
    public Task NextOperationStartsNormallyAfterPreviousWorkFinishesWhileMinimized() =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            using var progress = new Host.OperationProgressForm { Location = new(-30000, -30000) };
            var state = new Host.FileOperationState
            {
                Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy,
                Status = Host.FileOperationStatus.Running, CreatedUtc = DateTime.UtcNow,
            };
            progress.UpdateOperations([state], null);
            progress.WindowState = FormWindowState.Minimized;
            Assert.True(NativeMethods.IsIconic(progress.Handle));
            progress.UpdateOperations([], null);
            Assert.False(progress.Visible);

            state.Id = Guid.NewGuid();
            progress.UpdateOperations([state], null);
            Assert.True(progress.Visible);
            Assert.Equal(FormWindowState.Normal, progress.WindowState);
            Assert.False(NativeMethods.IsIconic(progress.Handle));
            AssertTaskbarWindow(progress);
            progress.UpdateOperations([], null);
            return Task.CompletedTask;
        });

    [Fact]
    public Task ProgressStaysAboveMainWindowAndBelowOtherApplicationsDuringRefresh() =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            using var progress = new Host.OperationProgressForm();
            using var otherWindow = new Form { ShowInTaskbar = false };
            var placement = new Host.OperationWindowPlacement
            {
                OwnerWindowHandle = owner.Handle.ToInt64(), OwnerProcessId = Environment.ProcessId,
            };
            var state = new Host.FileOperationState
            {
                Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy,
                Status = Host.FileOperationStatus.Running, CreatedUtc = DateTime.UtcNow,
            };

            // The initial delayed popup must also respect another application.
            otherWindow.Show();
            Raise(otherWindow.Handle);
            progress.UpdateOperations([state], placement);
            AssertAbove(otherWindow.Handle, progress.Handle);
            AssertAbove(progress.Handle, owner.Handle);
            Assert.False(progress.TopMost);
            Assert.Equal(0, GetWindowLong(progress.Handle, -20) & 8);

            // Returning to the main application brings progress back above it.
            Raise(owner.Handle);
            progress.UpdateOperations([state], placement);
            AssertAbove(progress.Handle, owner.Handle);

            Raise(otherWindow.Handle);
            for (int refresh = 0; refresh < 5; refresh++)
            {
                progress.UpdateOperations([state], placement);
                AssertAbove(otherWindow.Handle, progress.Handle);
                AssertAbove(progress.Handle, owner.Handle);
                Assert.Equal(0, GetWindowLong(progress.Handle, -20) & 8);
            }

            // A stale/reused main HWND must not attach progress to another app.
            placement.OwnerProcessId++;
            Assert.Equal(IntPtr.Zero, Host.OperationWindowOrder.FindOwner(placement));
            progress.UpdateOperations([], null);
            return Task.CompletedTask;
        });

    [Fact]
    public Task ClosingMainWindowDoesNotDestroyIndependentProgressWindow() =>
        PanelInitialLoadingTests.RunOnStaAsync(dispatcher =>
        {
            using var main = new Form { ShowInTaskbar = false };
            main.Show();
            using var progress = new Host.OperationProgressForm();
            var placement = new Host.OperationWindowPlacement
            {
                OwnerWindowHandle = main.Handle.ToInt64(), OwnerProcessId = Environment.ProcessId,
            };
            var state = new Host.FileOperationState
            {
                Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy,
                Status = Host.FileOperationStatus.Running, CreatedUtc = DateTime.UtcNow,
            };
            progress.UpdateOperations([state], placement);
            progress.WindowState = FormWindowState.Minimized;
            main.Close();
            progress.UpdateOperations([state], placement);
            Assert.False(progress.IsDisposed);
            Assert.True(progress.Visible);
            Assert.False(progress.TopMost);
            AssertTaskbarWindow(progress);
            NativeMethods.ShowWindow(progress.Handle, 9 /* SW_RESTORE */);
            Assert.False(NativeMethods.IsIconic(progress.Handle));
            progress.UpdateOperations([], null);
            return Task.CompletedTask;
        });

    private static void AssertTaskbarWindow(Form window)
    {
        Assert.True(window.ShowInTaskbar);
        int style = GetWindowLong(window.Handle, -20);
        Assert.NotEqual(0, style & 0x00040000 /* WS_EX_APPWINDOW */);
        Assert.Equal(0, style & 0x00000080 /* WS_EX_TOOLWINDOW */);
        Assert.Equal(IntPtr.Zero, NativeMethods.GetWindow(window.Handle, 4 /* GW_OWNER */));
    }

    private static void Raise(IntPtr window) =>
        Assert.True(SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, 0x0013));

    private static void AssertAbove(IntPtr upper, IntPtr lower)
    {
        for (IntPtr window = NativeMethods.GetWindow(lower, 3);
             window != IntPtr.Zero; window = NativeMethods.GetWindow(window, 3))
        {
            if (window == upper) return;
        }
        Assert.Fail("The operation window has the wrong position in the normal window order.");
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);
}

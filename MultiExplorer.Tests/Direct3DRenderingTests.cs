using System.Threading;
using System.Windows.Forms;

namespace MultiExplorer.Tests;

public sealed class Direct3DRenderingTests
{
    [Fact]
    public async Task Direct3DToggle_TurnsTheOverlayOnAndOffWithoutBreakingGdi()
    {
        await RunInStaAsync(() =>
        {
            using var list = new ManagedDetailsListView();
            list.Columns.Add("Name", 200);

            // The setting may arrive before the native handle exists; the
            // overlay must attach itself once the handle is created.
            list.SetDirect3DRendering(true);
            _ = list.Handle;

            Assert.True(
                PumpUntil(() => list.Direct3DRenderingActive),
                "The Direct3D overlay did not become active after enabling.");

            // Toggling off releases the swap chain immediately and hands row
            // painting back to the GDI owner-draw path.
            list.SetDirect3DRendering(false);
            Assert.False(list.Direct3DRenderingActive);

            // And toggling back on rebuilds a fresh surface.
            list.SetDirect3DRendering(true);
            Assert.True(
                PumpUntil(() => list.Direct3DRenderingActive),
                "The Direct3D overlay did not reactivate after re-enabling.");

            list.SetDirect3DRendering(false);
            Assert.False(list.Direct3DRenderingActive);
        });
    }

    [Fact]
    public async Task Direct3DSetting_IsOffByDefaultInSettings()
    {
        await RunInStaAsync(() =>
        {
            using var form = new SettingsForm(
                new SettingsDialogState(ApplicationTheme.Light,
                    0, 0, false, true, false, true, false, false, false, 100),
                () => { });
            Assert.False(form.UseDirect3DRendering);
        });
    }

    /// <summary>
    /// Pumps the STA message loop until the predicate holds. Continuations of
    /// the overlay's async initialization marshal back through the WinForms
    /// synchronization context, so messages must be dispatched while waiting.
    /// </summary>
    private static bool PumpUntil(Func<bool> condition, int timeoutMilliseconds = 15_000)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            Application.DoEvents();
            if (condition()) return true;
            Thread.Sleep(10);
        }

        return condition();
    }

    private static Task RunInStaAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var completed = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                action();
                completed.TrySetResult(true);
            }
            catch (Exception ex)
            {
                completed.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "MultiExplorer.Direct3DRenderingTest",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task;
    }
}

extern alias OperationHost;
using System.Diagnostics;
using System.Globalization;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class DeleteConfirmationZOrderTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConfirmationInAnotherProcess_StaysAboveRefreshingProgress(
        bool progressWasVisible, bool permanent)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var progress = new Host.OperationProgressForm { Location = new Point(-30000, -30000) };
            _ = progress.Handle;
            var state = new Host.FileOperationState
            {
                Id = Guid.NewGuid(), Status = Host.FileOperationStatus.Running,
                Phase = Host.FileOperationPhase.Transferring, Kind = Host.FileOperationKind.Copy,
                CreatedUtc = DateTime.UtcNow, TotalBytes = 100,
            };
            if (progressWasVisible) progress.UpdateOperations([state], null);

            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "MultiExplorer.Tests.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                ArgumentList = { "--delete-confirmation-test", permanent.ToString() },
            };
            using Process child = Process.Start(start)
                ?? throw new InvalidOperationException("Could not start the confirmation test host.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                string? handle = await child.StandardOutput.ReadLineAsync(timeout.Token);
                Assert.NotNull(handle);
                IntPtr confirmation = new(long.Parse(handle, CultureInfo.InvariantCulture));
                Assert.NotEqual(Environment.ProcessId, child.Id);
                Assert.Equal(confirmation, Host.OperationConfirmationWindow.FindVisible());
                for (int refresh = 0; refresh < 5; refresh++)
                {
                    if (refresh == 2) owner.Activate();
                    state.BytesCompleted++;
                    // Add another operation to exercise resizing during a refresh.
                    progress.UpdateOperations([state, new Host.FileOperationState
                    {
                        Id = new Guid("236567a2-b928-4410-a376-b7df026aa6a8"),
                        Status = Host.FileOperationStatus.Running,
                        Phase = Host.FileOperationPhase.Transferring,
                    }], null);
                    Assert.Equal(progressWasVisible, progress.Visible);
                    Assert.True(progress.Enabled);
                    if (progress.Visible) AssertAbove(confirmation, progress.Handle);
                    await Task.Delay(125, timeout.Token);
                }
                await child.StandardInput.WriteLineAsync("close");
                await child.WaitForExitAsync(timeout.Token);
                Assert.Equal(0, child.ExitCode);
                Assert.Equal(IntPtr.Zero, Host.OperationConfirmationWindow.FindVisible());

                // A dismissed confirmation must not suppress subsequent progress.
                progress.UpdateOperations([state], null);
                Assert.True(progress.Visible);
                Assert.True(progress.TopMost);
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync();
                }
            }
        });
    }

    internal static void RunDialogHost(string[] args)
    {
        bool permanent = bool.Parse(args[Array.IndexOf(args, "--delete-confirmation-test") + 1]);
        using var owner = new Form { ShowInTaskbar = false };
        using var dialog = new DeleteConfirmationDialog(
            permanent ? FileOperationKind.DeletePermanently : FileOperationKind.Delete,
            [@"C:\Confirmation test folder"])
        {
            TopMost = true,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-30000, -30000),
        };
        dialog.Shown += async (_, _) =>
        {
            try
            {
                await Console.Out.WriteLineAsync(dialog.Handle.ToInt64().ToString(CultureInfo.InvariantCulture));
                await Console.Out.FlushAsync();
                await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Environment.ExitCode = 1;
            }
            finally { dialog.DialogResult = DialogResult.Cancel; }
        };
        dialog.ShowDialog(owner);
    }

    private static void AssertAbove(IntPtr confirmation, IntPtr progress)
    {
        var seen = new HashSet<IntPtr>();
        IntPtr above = NativeMethods.GetWindow(progress, 3); // GW_HWNDPREV
        while (above != IntPtr.Zero && seen.Add(above))
        {
            if (above == confirmation) return;
            above = NativeMethods.GetWindow(above, 3);
        }
        Assert.Fail("The progress window covered a confirmation in the main application process.");
    }
}

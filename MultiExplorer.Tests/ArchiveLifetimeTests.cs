using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ArchiveLifetimeTests
{
    private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task CancellationWaitsForEveryArchiveToFinishCleanup()
    {
        var operations = new ArchiveOperationManager();
        using var firstCancellation = new CancellationTokenSource();
        using var secondCancellation = new CancellationTokenSource();
        using IDisposable first = operations.Start("Compressing first.zip", firstCancellation.Cancel);
        using IDisposable second = operations.Start("Compressing second.zip", secondCancellation.Cancel);
        Task idle = operations.WaitForIdleAsync();
        operations.CancelAll();
        Assert.True(firstCancellation.IsCancellationRequested);
        Assert.True(secondCancellation.IsCancellationRequested);
        Assert.False(idle.IsCompleted);
        first.Dispose();
        Assert.Equal(1, operations.ActiveCount);
        Assert.False(idle.IsCompleted);
        second.Dispose();
        await idle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, operations.ActiveCount);
        operations.StopAcceptingNewOperations();
        Assert.Throws<InvalidOperationException>(() => operations.Start("Late archive", static () => { }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task MainWindowOffersAllExitChoicesForCompression(int choiceValue)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async _ =>
        {
            var operations = new ArchiveOperationManager();
            using var cancellation = new CancellationTokenSource();
            using var main = new MainForm(new AppSettings { MinimizeToTray = false }, false, null,
                synchronizeStartupRegistration: static () => Task.CompletedTask,
                saveSettings: static _ => { }, archiveOperations: operations);
            var files = (OperationManager)typeof(MainForm).GetField("_operations", InstanceFields)!.GetValue(main)!;
            typeof(OperationManager).GetField("_initialDiscoveryComplete", InstanceFields)!.SetValue(files, true);
            typeof(MainForm).GetField("_browsersPreparedForExit", InstanceFields)!.SetValue(main, true);
            using IDisposable operation = operations.Start("Compressing: important.zip", cancellation.Cancel);
            var choice = (OperationExitChoice)choiceValue;
            string buttonName = choice switch
            {
                OperationExitChoice.StayOpen => "btnStayOpen",
                OperationExitChoice.ExitAndContinue => "btnContinue",
                OperationExitChoice.WaitInTray => "btnWait",
                _ => "btnCancelAndExit",
            };
            Exception? failure = null;
            using var timer = new System.Windows.Forms.Timer { Interval = 50 };
            timer.Tick += (_, _) =>
            {
                if (Application.OpenForms.OfType<OperationExitDialog>().FirstOrDefault() is not { } dialog) return;
                timer.Stop();
                try
                {
                    Assert.Equal("Compression in progress", dialog.Text);
                    Assert.Contains("important.zip", dialog.Controls.Find("operationDetails", true).Single().Text);
                    ((RoundedButton)dialog.Controls.Find(buttonName, true).Single()).PerformClick();
                }
                catch (Exception ex) { failure = ex; dialog.Close(); }
            };
            timer.Start();
            var closing = new FormClosingEventArgs(CloseReason.UserClosing, false);
            typeof(MainForm).GetMethod("OnFormClosing", InstanceFields | BindingFlags.DeclaredOnly)!.Invoke(main, [main, closing]);
            try
            {
                if (failure is not null) throw failure;
                Assert.Equal(choice != OperationExitChoice.ExitAndContinue, closing.Cancel);
                Assert.Equal(choice == OperationExitChoice.CancelAndExit, cancellation.IsCancellationRequested);
                Assert.Equal(1, operations.ActiveCount);
                Assert.Equal(choice != OperationExitChoice.ExitAndContinue, operations.AcceptingNewOperations);
                Task lifetime = main.ShutdownForApplicationExitAsync();
                Assert.False(lifetime.IsCompleted);
                typeof(MainForm).GetField("_exitWhenOperationsComplete", InstanceFields)!.SetValue(main, false);
                operation.Dispose();
                await lifetime.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                typeof(MainForm).GetField("_exitWhenOperationsComplete", InstanceFields)!.SetValue(main, false);
                typeof(MainForm).GetField("_skipOperationPrompt", InstanceFields)!.SetValue(main, true);
                operation.Dispose();
                main.Close();
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RealArchiveFinishesAfterMainClosesAndProgressRestoresFromMinimized(bool additionalOptions)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.ArchiveExit.");
        string source = Path.Combine(root.FullName, "source.txt");
        const string content = "Keep this content when compression outlives the main window.";
        await File.WriteAllTextAsync(source, content);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string stage = "Starting UI";
        var thread = new Thread(() =>
        {
            Exception? failure = null;
            var operations = new ArchiveOperationManager();
            var driverFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writer = new GatedWriter();
            using var main = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new(-30000, -30000) };
            using var pane = new PanelView(null, writer, archiveOperations: operations);
            main.Controls.Add(pane);
            using var context = new ViewerApplicationContext(main,
                () => Task.WhenAll(operations.WaitForIdleAsync(), driverFinished.Task));
            main.Shown += async (_, _) =>
            {
                try
                {
                    pane.RequestCreateArchive([source], ArchiveCreationFormat.Zip, additionalOptions);
                    stage = "Opening compression window";
                    Form window;
                    if (additionalOptions)
                    {
                        await UntilAsync(() => Application.OpenForms.OfType<ArchiveCreateDialog>().Any());
                        window = Application.OpenForms.OfType<ArchiveCreateDialog>().Single();
                        var create = (RoundedButton)window.Controls.Find("btnCreate", true).Single();
                        await UntilAsync(() => create.Enabled && window.Controls.Find("txtDestination", true).Single().Text.Length > 0);
                        stage = "Starting compression";
                        create.PerformClick();
                    }
                    else
                    {
                        await UntilAsync(() => Application.OpenForms.OfType<ArchiveExtractionProgressForm>().Any());
                        window = Application.OpenForms.OfType<ArchiveExtractionProgressForm>().Single();
                    }
                    await writer.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    stage = "Checking taskbar identity";
                    Assert.Equal(1, operations.ActiveCount);
                    Assert.Null(window.Owner);
                    Assert.True(window.ShowInTaskbar);
                    Assert.True(window.MinimizeBox);
                    Assert.NotNull(window.Icon);
                    Assert.Equal(ArchiveWindowIdentity.ApplicationUserModelId, ReadApplicationId(window.Handle));
                    window.WindowState = FormWindowState.Minimized;
                    stage = "Minimizing";
                    await UntilAsync(() => NativeMethods.IsIconic(window.Handle));
                    NativeMethods.ShowWindow(window.Handle, NativeMethods.SW_RESTORE);
                    stage = "Restoring";
                    await UntilAsync(() => !NativeMethods.IsIconic(window.Handle));
                    Assert.False(writer.Cancelled);
                    pane.ContinueArchivesAfterMainWindowCloses();
                    stage = "Closing main window";
                    main.Close();
                    Assert.True(main.IsDisposed);
                    await Task.Delay(80);
                    Assert.False(window.IsDisposed);
                    Assert.False(writer.Cancelled);
                    writer.Resume.TrySetResult();
                    stage = "Waiting for compression after main exit";
                    await operations.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
                    stage = "Checking completed archive";
                    Assert.NotNull(writer.Destination);
                    using ZipArchive archive = ZipFile.OpenRead(writer.Destination);
                    using var reader = new StreamReader(archive.GetEntry("source.txt")!.Open());
                    Assert.Equal(content, await reader.ReadToEndAsync());
                    Assert.Equal(content, await File.ReadAllTextAsync(source));
                    Assert.Empty(Directory.GetFiles(root.FullName, ".MultiExplorer-*.tmp"));
                }
                catch (Exception ex) { failure = new InvalidOperationException(stage, ex); }
                finally
                {
                    operations.CancelAll();
                    writer.Resume.TrySetResult();
                    if (!main.IsDisposed) main.Close();
                    driverFinished.TrySetResult();
                    if (failure is not null) context.ExitThread();
                }
            };
            try
            {
                Application.Run(context);
                if (failure is not null) finished.TrySetException(failure);
                else finished.TrySetResult();
            }
            catch (Exception ex) { finished.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await finished.Task.WaitAsync(TimeSpan.FromSeconds(30)); }
        catch (TimeoutException ex) { throw new TimeoutException(stage, ex); }
        finally { root.Delete(recursive: true); }
    }

    private static string? ReadApplicationId(IntPtr window)
    {
        Guid id = typeof(NativeMethods.IPropertyStore).GUID;
        Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(window, ref id, out var store));
        var key = new NativeMethods.PROPERTYKEY { fmtid = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
        try
        {
            Marshal.ThrowExceptionForHR(store.GetValue(ref key, out var value));
            try { return Marshal.PtrToStringUni(value.pointerValue); }
            finally { NativeMethods.PropVariantClear(ref value); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    private static async Task UntilAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!predicate()) await Task.Delay(20, timeout.Token);
    }

    private sealed class GatedWriter : IArchiveCreationService
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string? Destination { get; private set; }
        internal bool Cancelled { get; private set; }

        public async Task<OperationErrorAggregator?> CreateAsync(IReadOnlyList<string> sources, string destination,
            ArchiveCreationOptions options, bool overwrite, IProgress<ArchiveCreationProgress>? progress, CancellationToken cancellationToken)
        {
            Destination = destination;
            Started.TrySetResult();
            try
            {
                await Resume.Task.WaitAsync(cancellationToken);
                return await new ArchiveCreationService().CreateAsync(sources, destination, options, overwrite, progress, cancellationToken);
            }
            catch (OperationCanceledException) { Cancelled = true; throw; }
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out NativeMethods.IPropertyStore store);
}

using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace MultiExplorer.Tests;

public sealed class PreviewPaneHandlerTests
{
    private const int AccessDenied = unchecked((int)0x80070005);

    [Fact]
    public void Factory_UsesOnlyLocalServerAndInitializesFileOnlyHandler()
    {
        Guid expectedClsid = Guid.NewGuid();
        var handler = new FileHandler();
        var factory = new ShellPreviewHandlerFactory(_ => expectedClsid, (clsid, context) =>
        {
            Assert.Equal(expectedClsid, clsid);
            Assert.Equal(4u, context);
            return handler;
        });

        var session = factory.Create("sample.md");
        Assert.NotNull(session);
        Assert.Equal("sample.md", handler.InitializedPath);
        Assert.Equal(0u, handler.Mode);
        Assert.Equal(0, handler.ItemInitializations);
        Assert.Equal(0, handler.Previews);

        session.Unload();
        ((IDisposable)session).Dispose();
        Assert.Equal(1, handler.Unloads);
    }

    [Fact]
    public void Factory_PrefersNativeStreamAndKeepsItReadableUntilUnload()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "Preview content");
            var handler = new StreamHandler();
            var factory = CreateFactory(handler);
            var session = factory.Create(path);
            Assert.NotNull(session);
            Assert.NotNull(handler.Stream);
            Assert.Null(handler.InitializedPath);
            Assert.Equal(0u, handler.Mode);
            ((IDisposable)session).Dispose();
            Assert.Equal("Preview content", handler.TextReadDuringUnload);
            Assert.Equal(1, handler.Unloads);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Factory_FailedFileInitializationUnloadsWithoutRetryingItem()
    {
        var handler = new FileHandler { InitializationResult = AccessDenied };
        var factory = CreateFactory(handler);

        Assert.Throws<UnauthorizedAccessException>(() => factory.Create("sample.md"));
        Assert.Equal(0, handler.ItemInitializations);
        Assert.Equal(1, handler.Unloads);
        Assert.Equal(0, handler.Previews);
    }

    [Fact]
    public void Factory_FailedStreamInitializationUnloadsWithoutRetryingFile()
    {
        string path = Path.GetTempFileName();
        try
        {
            var handler = new StreamHandler { InitializationResult = AccessDenied };
            Assert.Throws<UnauthorizedAccessException>(() => CreateFactory(handler).Create(path));
            Assert.Null(handler.InitializedPath);
            Assert.Equal(0, handler.ItemInitializations);
            Assert.Equal(1, handler.Unloads);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Factory_ActivationFailureDoesNotRetryInProcess()
    {
        int attempts = 0;
        var factory = new ShellPreviewHandlerFactory(_ => Guid.NewGuid(), (_, context) =>
        {
            attempts++;
            Assert.Equal(4u, context);
            throw new COMException("Unavailable server");
        });

        Assert.Throws<COMException>(() => factory.Create("sample.md"));
        Assert.Equal(1, attempts);
    }

    [Theory]
    [InlineData("window")]
    [InlineData("rect")]
    [InlineData("preview")]
    public async Task Pane_RenderFailureUnloadsAndDoesNotRetryWhileSelectionIsUnchanged(string failure)
    {
        await WithPaneAsync(async (pane, factory, path) =>
        {
            var handler = new FakeHandler { FailingStage = failure };
            factory.CreateHandler = _ => handler;
            pane.Preview(path);
            pane.Preview(path);
            await WaitUntilAsync(() => Unavailable(pane));
            Assert.Equal(1, factory.Calls);
            Assert.Equal(1, handler.Unloads);
            Assert.Equal(1, handler.Disposals);
            Assert.False(ActiveHandler(pane));
            pane.Preview(null);
            Assert.False(Unavailable(pane));
            var retryHandler = new FakeHandler();
            factory.CreateHandler = _ => retryHandler;
            pane.Preview(path);
            await WaitUntilAsync(() => ActiveHandler(pane));
            Assert.Equal(2, factory.Calls);
            pane.Preview(null);
            await WaitUntilAsync(() => retryHandler.Disposals == 1);
            Assert.Equal(1, retryHandler.Unloads);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pane_UnavailableHandlerDoesNotRetryUntilReopened(bool throws)
    {
        await WithPaneAsync(async (pane, factory, path) =>
        {
            factory.CreateHandler = _ => throws ? throw new COMException("Unavailable") : null;
            pane.Preview(path);
            await WaitUntilAsync(() => Unavailable(pane));
            pane.Preview(path);
            Assert.Equal(1, factory.Calls);
            pane.Visible = false;
            pane.Visible = true;
            pane.Preview(path);
            await WaitUntilAsync(() => Unavailable(pane));
            Assert.Equal(2, factory.Calls);
        });
    }

    [Fact]
    public async Task Pane_HidingUnloadsActiveHandlerAndClearWorksWithoutHandle()
    {
        await WithPaneAsync(async (pane, factory, path) =>
        {
            var handler = new FakeHandler();
            factory.CreateHandler = _ => handler;
            pane.Preview(path);
            await WaitUntilAsync(() => ActiveHandler(pane));
            pane.Visible = false;
            Assert.False(ActiveHandler(pane));
            await WaitUntilAsync(() => handler.Disposals == 1);
            Assert.Equal(1, handler.Unloads);
            typeof(Control).GetMethod("DestroyHandle", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(pane, null);
            Assert.False(pane.IsHandleCreated);
            pane.Preview(null);
            Assert.Equal(1, handler.Disposals);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pane_ClearDuringActivationOrRenderingDiscardsTheLateHandler(bool duringRendering)
    {
        await WithPaneAsync(async (pane, factory, path) =>
        {
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Block() { entered.TrySetResult(); release.Wait(TimeSpan.FromSeconds(10)); }
            var handler = new FakeHandler();
            factory.CreateHandler = _ => { if (!duringRendering) Block(); return handler; };
            if (duringRendering) handler.OnPreview = Block;
            pane.Preview(path);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                pane.Preview(null);
                Assert.False(ActiveHandler(pane));
                Assert.False(Unavailable(pane));
            }
            finally { release.Set(); }
            await WaitUntilAsync(() => handler.Disposals == 1);
            Assert.Equal(duringRendering ? 1 : 0, handler.Previews);
            Assert.Equal(1, handler.Unloads);
            Assert.False(ActiveHandler(pane));
        });
    }

    [Fact]
    public async Task Pane_ReentrantSelectionPollingDoesNotActivateTheSameHandlerAgain()
    {
        await WithPaneAsync(async (pane, factory, path) =>
        {
            var handler = new FakeHandler();
            factory.CreateHandler = _ =>
            {
                pane.Invoke((Action)(() => pane.Preview(path)));
                return handler;
            };
            pane.Preview(path);
            await WaitUntilAsync(() => ActiveHandler(pane));
            Assert.Equal(1, factory.Calls);
            Assert.Equal(1, handler.Previews);
        });
    }

    [Theory]
    [InlineData("create")]
    [InlineData("preview")]
    [InlineData("unload")]
    public async Task SlowHandler_DoesNotBlockUiOrDisposal_AndWorkerExits(string stage)
    {
        await WithPaneAsync(async (pane, factory, path) =>
        {
            int uiThread = Environment.CurrentManagedThreadId;
            int previewThread = 0;
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Block()
            {
                previewThread = Environment.CurrentManagedThreadId;
                Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(10));
            }
            var handler = new FakeHandler();
            factory.CreateHandler = _ => { if (stage == "create") Block(); return handler; };
            if (stage == "preview") handler.OnPreview = Block;
            if (stage == "unload") handler.OnUnload = Block;
            pane.Preview(path);
            var worker = (PreviewHandlerWorker)typeof(PreviewPane).GetField("_handlerWorker",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane)!;
            try
            {
                if (stage == "unload")
                {
                    await WaitUntilAsync(() => ActiveHandler(pane));
                    pane.Preview(null);
                }
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                pane.Width += 20;
                await Task.Delay(30); // The UI message loop remains responsive while COM is blocked.
                Assert.NotEqual(uiThread, previewThread);
                pane.Dispose();
                Assert.False(worker.Completion.IsCompleted);
            }
            finally { release.Set(); }
            await worker.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, handler.Unloads);
            Assert.Equal(1, handler.Disposals);
        });
    }

    [Fact]
    public async Task ThemeChangeDuringActivation_CancelsOldHandlerAndLoadsReplacement()
    {
        await WithPaneAsync(async (pane, factory, path) =>
        {
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var oldHandler = new FakeHandler();
            var replacement = new FakeHandler();
            factory.CreateHandler = _ =>
            {
                if (factory.Calls != 1) return replacement;
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(10));
                return oldHandler;
            };
            pane.Preview(path);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                pane.ApplyTheme();
            }
            finally { release.Set(); }
            await WaitUntilAsync(() => ActiveHandler(pane));
            Assert.Equal(2, factory.Calls);
            Assert.Equal(1, oldHandler.Disposals);
            Assert.Equal(1, replacement.Previews);
        });
    }

    [Fact]
    public async Task RapidSelectionChanges_DoNotAccumulateBehindBlockedPreview()
    {
        await WithPaneAsync(async (pane, factory, path) =>
        {
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new FakeHandler { OnPreview = () =>
            {
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(10));
            } };
            factory.CreateHandler = _ => handler;
            pane.Preview(path);
            var worker = (PreviewHandlerWorker)typeof(PreviewPane).GetField("_handlerWorker",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane)!;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                for (int i = 0; i < 200; i++) pane.Preview(path + i);
                var queue = (System.Collections.ICollection)typeof(PreviewHandlerWorker)
                    .GetField("_work", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(worker)!;
                Assert.True(queue.Count <= 3, $"Retained {queue.Count} queued requests.");
                pane.Dispose();
            }
            finally { release.Set(); }
            await worker.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, handler.Disposals);
        });
    }

    [Fact]
    public async Task FailedResize_ReleasesHandlerAndShowsUnavailableWithoutRetrying()
    {
        await WithPaneAsync(async (pane, factory, path) =>
        {
            var handler = new FakeHandler { FailingStage = "resize" };
            factory.CreateHandler = _ => handler;
            pane.Preview(path);
            await WaitUntilAsync(() => handler.Disposals == 1);
            pane.Preview(path);
            Assert.True(Unavailable(pane));
            Assert.False(ActiveHandler(pane));
            Assert.Equal(1, factory.Calls);
            Assert.Equal(1, handler.Unloads);
        });
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private static ShellPreviewHandlerFactory CreateFactory(NativeMethods.IPreviewHandler handler) =>
        new(_ => Guid.NewGuid(), (_, _) => handler);

    private static bool ActiveHandler(PreviewPane pane) =>
        (bool)typeof(PreviewPane).GetField("_handlerActive", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane)!;

    private static bool Unavailable(PreviewPane pane) =>
        (bool)typeof(PreviewPane)
            .GetField("_previewUnavailable", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane)!;

    private static async Task WithPaneAsync(Func<PreviewPane, FakeFactory, string, Task> test)
    {
        string path = Path.Combine(Path.GetTempPath(), $"MultiExplorer.Preview.{Guid.NewGuid():N}.md");
        await File.WriteAllTextAsync(path, "# Safe fixture, never passed to a real preview handler");
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form
                {
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-30000, -30000),
                    Size = new Size(500, 400),
                };
                var factory = new FakeFactory();
                using var pane = new PreviewPane(factory) { Dock = DockStyle.Fill };
                form.Controls.Add(pane);
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        await test(pane, factory, path);
                        completion.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        completion.TrySetException(ex);
                    }
                    finally
                    {
                        form.Close();
                    }
                };
                Application.Run(form);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await Task.Run(() => thread.Join(TimeSpan.FromSeconds(5)));
            File.Delete(path);
        }
    }

    private sealed class FakeFactory : IPreviewHandlerFactory
    {
        public Func<string, NativeMethods.IPreviewHandler?> CreateHandler { get; set; } = _ => null;
        public int Calls { get; private set; }
        public NativeMethods.IPreviewHandler? Create(string filePath)
        {
            Calls++;
            return CreateHandler(filePath);
        }
    }

    private class FakeHandler : NativeMethods.IPreviewHandler, IDisposable
    {
        public string? FailingStage { get; init; }
        public Action? OnPreview { get; set; }
        public Action? OnUnload { get; set; }
        public int Previews { get; private set; }
        public int Unloads { get; private set; }
        public int Disposals { get; private set; }
        public int SetWindow(IntPtr window, ref NativeMethods.RECT rect) => FailingStage == "window" ? AccessDenied : 0;
        public int SetRect(ref NativeMethods.RECT rect) => FailingStage == "rect"
            || FailingStage == "resize" && Previews > 0 ? AccessDenied : 0;
        public int DoPreview()
        {
            Previews++;
            OnPreview?.Invoke();
            return FailingStage == "preview" ? AccessDenied : 0;
        }
        public virtual int Unload() { Unloads++; OnUnload?.Invoke(); return 0; }
        public int SetFocus() => 0;
        public int QueryFocus(out IntPtr window) { window = IntPtr.Zero; return 0; }
        public int TranslateAccelerator(ref NativeMethods.MSG message) => 1;
        public void Dispose() => Disposals++;
    }

    private class FileHandler : FakeHandler, NativeMethods.IInitializeWithFile, NativeMethods.IInitializeWithItem
    {
        public int InitializationResult { get; init; }
        public string? InitializedPath { get; private set; }
        public uint Mode { get; protected set; }
        public int ItemInitializations { get; private set; }
        public int Initialize(string path, uint mode)
        {
            InitializedPath = path;
            Mode = mode;
            return InitializationResult;
        }
        public int Initialize(NativeMethods.IShellItem item, uint mode)
        {
            ItemInitializations++;
            return 0;
        }
    }

    private sealed class StreamHandler : FileHandler, NativeMethods.IInitializeWithStream
    {
        public IStream? Stream { get; private set; }
        public string? TextReadDuringUnload { get; private set; }
        public int Initialize(IStream stream, uint mode)
        {
            Stream = stream;
            Mode = mode;
            return InitializationResult;
        }
        public override int Unload()
        {
            if (Stream is { } stream)
            {
                stream.Stat(out var stat, 1);
                byte[] buffer = new byte[checked((int)stat.cbSize)];
                stream.Read(buffer, buffer.Length, IntPtr.Zero);
                TextReadDuringUnload = System.Text.Encoding.UTF8.GetString(buffer);
            }
            return base.Unload();
        }
    }
}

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
        await WithPaneAsync((pane, factory, path) =>
        {
            var handler = new FakeHandler { FailingStage = failure };
            factory.CreateHandler = _ => handler;
            pane.Preview(path);
            pane.Preview(path);

            Assert.Equal(1, factory.Calls);
            Assert.Equal(1, handler.Unloads);
            Assert.Equal(1, handler.Disposals);
            Assert.Null(ActiveHandler(pane));
            Assert.True(Unavailable(pane));

            pane.Preview(null);
            Assert.False(Unavailable(pane));
            var retryHandler = new FakeHandler();
            factory.CreateHandler = _ => retryHandler;
            pane.Preview(path);
            Assert.Equal(2, factory.Calls);
            Assert.Same(retryHandler, ActiveHandler(pane));
            pane.Preview(null);
            Assert.Equal(1, retryHandler.Unloads);
            Assert.Equal(1, retryHandler.Disposals);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pane_UnavailableHandlerDoesNotRetryUntilReopened(bool throws)
    {
        await WithPaneAsync((pane, factory, path) =>
        {
            factory.CreateHandler = _ => throws ? throw new COMException("Unavailable") : null;
            pane.Preview(path);
            pane.Preview(path);
            Assert.Equal(1, factory.Calls);
            Assert.True(Unavailable(pane));

            pane.Visible = false;
            pane.Visible = true;
            pane.Preview(path);
            Assert.Equal(2, factory.Calls);
        });
    }

    [Fact]
    public async Task Pane_HidingUnloadsActiveHandlerAndClearWorksWithoutHandle()
    {
        await WithPaneAsync((pane, factory, path) =>
        {
            var handler = new FakeHandler();
            factory.CreateHandler = _ => handler;
            pane.Preview(path);
            Assert.Same(handler, ActiveHandler(pane));

            pane.Visible = false;
            Assert.Null(ActiveHandler(pane));
            Assert.Equal(1, handler.Unloads);
            Assert.Equal(1, handler.Disposals);
            typeof(Control).GetMethod("DestroyHandle", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(pane, null);
            Assert.False(pane.IsHandleCreated);
            pane.Preview(null);
            Assert.Equal(1, handler.Unloads);
            Assert.Equal(1, handler.Disposals);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pane_ClearDuringActivationOrRenderingDiscardsTheLateHandler(bool duringRendering)
    {
        await WithPaneAsync((pane, factory, path) =>
        {
            var handler = new FakeHandler();
            factory.CreateHandler = _ =>
            {
                if (!duringRendering)
                    pane.Preview(null);
                return handler;
            };
            if (duringRendering)
                handler.OnPreview = () => pane.Preview(null);

            pane.Preview(path);

            Assert.Null(ActiveHandler(pane));
            Assert.False(Unavailable(pane));
            Assert.Equal(duringRendering ? 1 : 0, handler.Previews);
            Assert.Equal(1, handler.Unloads);
            Assert.Equal(1, handler.Disposals);
        });
    }

    [Fact]
    public async Task Pane_ReentrantSelectionPollingDoesNotActivateTheSameHandlerAgain()
    {
        await WithPaneAsync((pane, factory, path) =>
        {
            var handler = new FakeHandler();
            factory.CreateHandler = _ =>
            {
                pane.Preview(path);
                return handler;
            };

            pane.Preview(path);

            Assert.Equal(1, factory.Calls);
            Assert.Same(handler, ActiveHandler(pane));
            Assert.Equal(1, handler.Previews);
        });
    }

    [Fact]
    public async Task Pane_ClearDuringOldHandlerUnloadPreventsStartingTheNextPreview()
    {
        await WithPaneAsync((pane, factory, path) =>
        {
            var handler = new FakeHandler();
            factory.CreateHandler = _ => handler;
            pane.Preview(path);
            handler.OnUnload = () => pane.Preview(null);
            string nextPath = Path.ChangeExtension(path, ".txt");
            try
            {
                File.WriteAllText(nextPath, "A superseded selection must not reappear.");
                pane.Preview(nextPath);

                Assert.Equal(1, factory.Calls);
                Assert.Null(ActiveHandler(pane));
                Assert.Null(typeof(PreviewPane)
                    .GetField("_currentPath", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane));
                var text = (RichTextBox)typeof(PreviewPane)
                    .GetField("_textPreview", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane)!;
                Assert.False(text.Visible);
                Assert.Equal(1, handler.Unloads);
                Assert.Equal(1, handler.Disposals);
            }
            finally
            {
                File.Delete(nextPath);
            }
        });
    }

    private static ShellPreviewHandlerFactory CreateFactory(NativeMethods.IPreviewHandler handler) =>
        new(_ => Guid.NewGuid(), (_, _) => handler);

    private static NativeMethods.IPreviewHandler? ActiveHandler(PreviewPane pane) =>
        (NativeMethods.IPreviewHandler?)typeof(PreviewPane)
            .GetField("_handler", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane);

    private static bool Unavailable(PreviewPane pane) =>
        (bool)typeof(PreviewPane)
            .GetField("_previewUnavailable", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pane)!;

    private static async Task WithPaneAsync(Action<PreviewPane, FakeFactory, string> test)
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
                form.Shown += (_, _) =>
                {
                    try
                    {
                        test(pane, factory, path);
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
        public int SetRect(ref NativeMethods.RECT rect) => FailingStage == "rect" ? AccessDenied : 0;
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

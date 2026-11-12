using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ViewerInputRegressionTests(ITestOutputHelper output)
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData("owner")]
    [InlineData("viewer")]
    [InlineData("close")]
    public Task DisposedViewer_DoesNotInterceptLaterKeyboardMessages(string mode) =>
        PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var viewer = CreateViewer(owner);
            viewer.Show(owner);
            await Task.Yield();
            if (mode == "owner") owner.Dispose();
            else if (mode == "viewer") viewer.Dispose();
            else viewer.Close();
            Assert.True(viewer.IsDisposed);
            foreach (Keys key in new[] { Keys.Space, Keys.Escape })
            {
                Message message = Message.Create(0, 0x100, (nint)key, 0);
                Assert.False(Application.FilterMessage(ref message));
                Assert.False(viewer.PreFilterMessage(ref message));
            }
        });

    [Fact]
    public Task Space_ReachesButtonsTextAndThePreviewSurface_WhileEscapeCloses() =>
        PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var viewer = CreateViewer(owner);
            viewer.Show(owner);
            await Task.Yield();
            Assert.Same(viewer.Controls.Find("pnlPreview", true).Single(), viewer.ActiveControl);
            foreach (string name in new[] { "btnOpen", "btnClose" })
            {
                Control button = viewer.Controls.Find(name, true).Single();
                Message space = Message.Create(button.Handle, 0x100, (nint)Keys.Space, 0);
                Assert.False(Application.FilterMessage(ref space));
                Assert.False(viewer.IsDisposed);
            }
            viewer.Controls.Find("btnOpen", true).Single().Focus();
            viewer.SetFile("next-preview.txt");
            Assert.Same(viewer.Controls.Find("pnlPreview", true).Single(), viewer.ActiveControl);
            using var text = new TextBox();
            viewer.Controls.Add(text);
            Message typedSpace = Message.Create(text.Handle, 0x100, (nint)Keys.Space, 0);
            Assert.False(viewer.PreFilterMessage(ref typedSpace));
            Message backgroundSpace = Message.Create(viewer.PreviewHandle, 0x100, (nint)Keys.Space, 0);
            Assert.False(Application.FilterMessage(ref backgroundSpace));
            Assert.False(viewer.PreFilterMessage(ref backgroundSpace));
            Assert.False(viewer.IsDisposed);
            Message escape = Message.Create(viewer.PreviewHandle, 0x100, (nint)Keys.Escape, 0);
            Assert.True(Application.FilterMessage(ref escape));
            Assert.True(viewer.IsDisposed);
        });

    [Theory]
    [InlineData(System.Windows.Input.Key.Space, System.Windows.Input.ModifierKeys.None, false)]
    [InlineData(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.None, false)]
    [InlineData(System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None, true)]
    [InlineData(System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.Control, false)]
    [InlineData(System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.Shift, false)]
    [InlineData(System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.Alt, false)]
    public Task RendererPolicy_OnlyUnmodifiedEscapeCloses(System.Windows.Input.Key key,
        System.Windows.Input.ModifierKeys modifiers, bool expected) =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            MethodInfo policy = RendererType("PreviewKeyboardPolicy").GetMethod("IsCloseKey",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            Assert.Equal(expected, policy.Invoke(null, [key, modifiers]));
            return Task.CompletedTask;
        });

    [Fact]
    public void RendererHook_PassesSpaceThroughAndKeepsEscape()
    {
        Type type = RendererType("ViewerKeyboardHook");
        object hook = RuntimeHelpers.GetUninitializedObject(type);
        int closes = 0;
        NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out uint foregroundProcess);
        type.GetField("_processId", Hidden)!.SetValue(hook, foregroundProcess);
        type.GetField("_close", Hidden)!.SetValue(hook, (Action)(() => closes++));
        type.GetField("_owner", Hidden)!.SetValue(hook, (Func<nint>)(() => 0));
        MethodInfo filter = type.GetMethod("Filter", Hidden)!;
        nint data = Marshal.AllocHGlobal(32);
        try
        {
            Marshal.WriteInt32(data, (int)Keys.Space);
            filter.Invoke(hook, [0, (nint)0x100, data]);
            Assert.Equal(0, closes);
            Marshal.WriteInt32(data, (int)Keys.Escape);
            Assert.NotEqual(0, (nint)filter.Invoke(hook, [0, (nint)0x100, data])!);
            Assert.Equal(1, closes);
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    [Fact]
    public async Task RepeatedSpaceRequest_KeepsTheExistingPreviewAndEscapeClosesIt()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.PreviewEscape.");
        try
        {
            string path = Path.Combine(root.FullName, "preview.txt");
            await File.WriteAllTextAsync(path, "Repeated Space must keep this preview open.");
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                await using var viewer = new BundledFileViewerSession(offscreen: true);
                await viewer.ToggleAsync(owner, path);
                BuiltInFileViewerForm window = Assert.IsType<BuiltInFileViewerForm>(viewer.PreviewWindow);
                int? process = viewer.ProcessId;
                await viewer.ToggleAsync(owner, path);
                Assert.Same(window, viewer.PreviewWindow);
                Assert.NotNull(viewer.CurrentPreview);
                Assert.Equal(process, viewer.ProcessId);
                using var keysReleased = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (Control.ModifierKeys != Keys.None)
                    await Task.Delay(20, keysReleased.Token);
                Message escape = Message.Create(window.PreviewHandle, 0x100, (nint)Keys.Escape, 0);
                string keyState = $"Esc modifiers={Control.ModifierKeys}; disposed={window.IsDisposed}; "
                    + $"handle={window.IsHandleCreated}; child={NativeMethods.IsChild(window.Handle, escape.HWnd)}.";
                Assert.True(window.PreFilterMessage(ref escape), keyState);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (viewer.PreviewWindow is not null || viewer.CurrentPreview is not null)
                    await Task.Delay(10, timeout.Token);
                Assert.Equal(process, viewer.ProcessId);
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task ResizeBurst_SendsLatestViewportWithoutACommandBacklog()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ResizeBurst.").FullName;
        try
        {
            string path = Path.Combine(root, "preview.txt");
            await File.WriteAllTextAsync(path, "Resize coalescing sample");
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                await using var viewer = new BundledFileViewerSession(offscreen: true);
                await viewer.ToggleAsync(owner, path);
                var before = await viewer.InspectAsync();
                var commands = (SemaphoreSlim)typeof(BundledFileViewerSession).GetField("_commands", Hidden)!.GetValue(viewer)!;
                await commands.WaitAsync();
                try
                {
                    for (int index = 0; index < 500; index++)
                        viewer.PreviewWindow!.ClientSize = new Size(900 + index % 70, 680 + index % 13);
                }
                finally { commands.Release(); }
                var after = await viewer.InspectAsync();
                Assert.InRange(after.ResizeNotifications - before.ResizeNotifications, 1, 2);
                NativeMethods.GetClientRect((nint)after.WindowHandle, out NativeMethods.RECT bounds);
                Assert.Equal(viewer.PreviewWindow!.ViewportSize, new Size(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top));
                output.WriteLine($"500 resize changes produced {after.ResizeNotifications - before.ResizeNotifications} notifications; final size {viewer.PreviewWindow.ViewportSize}.");
            });
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static BuiltInFileViewerForm CreateViewer(Control owner) => new(owner)
    {
        StartPosition = FormStartPosition.Manual,
        Location = new Point(-30000, -30000),
    };

    private static Type RendererType(string name) => Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory,
        "BuiltInViewer", "MultiExplorer.ViewerHost.exe")).GetType("MultiExplorer.ViewerHost." + name, throwOnError: true)!;
}

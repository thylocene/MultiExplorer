using System.Threading;
using System.Windows.Forms;
using System.Reflection;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace MultiExplorer.Tests;

public sealed class Direct3DRenderingTests
{
    [Fact]
    public Task SwapChain_KeepsExistingTextAtOneToOnePixelsDuringResize() => RunInStaAsync(() =>
    {
        using var surface = new Control { Size = new Size(800, 200) };
        using Direct3DPaneRenderer? renderer = Direct3DPaneRenderer.TryCreateCore(out string? error);
        Assert.True(renderer is not null, error);
        renderer.AttachSurface(surface.Handle, surface.Width, surface.Height, 96);
        IDXGISwapChain1 swapChain = Field<IDXGISwapChain1>(renderer, "_swapChain");
        surface.Size = new Size(1200, 200);
        // Inspect the actual DXGI object during the interval before a new frame.
        Assert.Equal(800u, swapChain.Description1.Width);
        Assert.Equal(Scaling.None, swapChain.Description1.Scaling);
        Assert.Equal(SwapChainFlags.None, swapChain.Description1.Flags);

        using var icons = new ImageList();
        foreach (Color background in new[] { Color.White, Color.FromArgb(32, 32, 32) })
        {
            renderer.Render(new Direct3DScene([], background, Color.Gray, background, Color.Gray,
                icons, 1, "Segoe UI", 12, FontStyle.Regular));
            Assert.Equal(new Vortice.Mathematics.Color4(
                background.R / 255f, background.G / 255f, background.B / 255f, 1f), swapChain.BackgroundColor);
        }
    });

    [Theory]
    [InlineData(96)]
    [InlineData(144)]
    [InlineData(192)]
    [InlineData(240)]
    public Task ResizingSurface_PreservesRenderedNameGlyphPixels(int dpi) => RunInStaAsync(() =>
    {
        int Scale(int value) => value * dpi / 96;
        using var surface = new Control { Size = new Size(Scale(800), Scale(100)) };
        using Direct3DPaneRenderer? renderer = Direct3DPaneRenderer.TryCreateCore(out string? error);
        Assert.True(renderer is not null, error);
        renderer.AttachSurface(surface.Handle, surface.Width, surface.Height, dpi);
        using var icons = new ImageList();
        var cell = new Direct3DCellScene("Example 000123.txt", Scale(20), Scale(500), Scale(600),
            HorizontalAlignment.Left, Color.Black);
        var row = new Direct3DRowScene(0, Scale(24), Color.White, -1, false, 0,
            false, false, 0, 0, false, Color.Black, [cell]);
        var scene = new Direct3DScene([row], Color.White, Color.Gray, Color.White, Color.Gray,
            icons, 1, "Segoe UI", Scale(12), System.Drawing.FontStyle.Regular);
        byte[] PaintAndReadName()
        {
            // Populate both flip-sequential buffers before reading the pixels.
            renderer.Render(scene);
            renderer.Render(scene);
            return ReadPixels(renderer, Scale(450), Scale(24));
        }
        byte[] original = PaintAndReadName();
        Assert.True(original.Where((_, index) => index % 4 != 3).Any(value => value < 128),
            "The GPU readback must contain drawn glyphs.");
        Assert.True(original.Where((_, index) => index % 4 != 3).Any(value => value == 255),
            "The GPU readback must contain the white background.");
        foreach (int width in new[] { 1100, 650, 900 })
        {
            surface.Width = Scale(width);
            renderer.Resize(surface.Width, surface.Height, dpi);
            Assert.Equal(original, PaintAndReadName());
        }
    });

    private static byte[] ReadPixels(Direct3DPaneRenderer renderer, int width, int height)
    {
        var device = Field<ID3D11Device>(renderer, "_device");
        var context = Field<ID3D11DeviceContext>(renderer, "_deviceContext");
        var buffer = Field<ID3D11Texture2D>(renderer, "_backBuffer");
        Texture2DDescription description = buffer.Description;
        description.Usage = ResourceUsage.Staging;
        description.BindFlags = BindFlags.None;
        description.CPUAccessFlags = CpuAccessFlags.Read;
        description.MiscFlags = ResourceOptionFlags.None;
        using ID3D11Texture2D staging = device.CreateTexture2D(description);
        context.CopyResource(staging, buffer);
        context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None, out MappedSubresource mapped).CheckError();
        try
        {
            var pixels = new byte[width * height * 4];
            for (int row = 0; row < height; row++)
                Marshal.Copy(IntPtr.Add(mapped.DataPointer, checked((int)(row * mapped.RowPitch))),
                    pixels, row * width * 4, width * 4);
            return pixels;
        }
        finally { context.Unmap(staging, 0); }
    }

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    [Fact]
    public async Task TextLayouts_ReuseUnchangedTextRespectGeometryAndReleaseEvictedResources()
    {
        await RunInStaAsync(() =>
        {
            using Direct3DPaneRenderer? renderer = Direct3DPaneRenderer.TryCreateCore(out string? error);
            Assert.True(renderer is not null, error);
            using var icons = new ImageList();
            var scene = new Direct3DScene([], Color.White, Color.Gray, Color.White, Color.Gray,
                icons, 1, "Segoe UI", 12, FontStyle.Regular);
            var cell = new Direct3DCellScene("report.txt", 20, 200, 230, HorizontalAlignment.Left, Color.Black);
            var getLayout = typeof(Direct3DPaneRenderer).GetMethod("GetTextLayout",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var cache = (System.Collections.IDictionary)typeof(Direct3DPaneRenderer).GetField("_textLayouts",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(renderer)!;
            Vortice.DirectWrite.IDWriteTextLayout Layout(Direct3DScene value, Direct3DCellScene text, float height = 20) =>
                (Vortice.DirectWrite.IDWriteTextLayout)getLayout.Invoke(renderer, [value, text, height])!;

            var original = Layout(scene, cell);
            Assert.Same(original, Layout(scene, cell with { TextX = 40, Foreground = Color.White }));
            Assert.NotSame(original, Layout(scene, cell with { TextWidth = 100 }));
            Assert.NotSame(original, Layout(scene, cell with { Alignment = HorizontalAlignment.Right }));
            Assert.NotSame(original, Layout(scene, cell, height: 30));
            Assert.NotSame(original, Layout(scene with { FontSizeInPixels = 24 }, cell));
            Assert.NotSame(original, Layout(scene with { FontStyle = FontStyle.Bold }, cell));
            Assert.Same(original, Layout(scene, cell));

            var recent = original;
            for (int index = 0; index < Direct3DPaneRenderer.MaximumCachedTextLayouts + 1; index++)
                recent = Layout(scene, cell with { Text = $"file-{index}.txt" });
            Assert.Equal(Direct3DPaneRenderer.MaximumCachedTextLayouts, cache.Count);
            Assert.Equal(IntPtr.Zero, original.NativePointer);
            Assert.NotEqual(IntPtr.Zero, recent.NativePointer);
            Assert.Same(recent, Layout(scene, cell with { Text = $"file-{Direct3DPaneRenderer.MaximumCachedTextLayouts}.txt" }));
            renderer.Dispose();
            Assert.Empty(cache);
            Assert.Equal(IntPtr.Zero, recent.NativePointer);
        });
    }

    [Fact]
    public async Task Direct3DToggle_TurnsTheOverlayOnAndOffWithoutBreakingGdi()
    {
        await RunInStaAsync(() =>
        {
            using var list = new ManagedDetailsListView();
            list.Columns.Add("Name", 200);

            // The setting may arrive before the native handle exists; the
            // overlay must attach itself once the handle is created.
            list.DeferDirect3DForStartup(true);
            list.SetDirect3DRendering(true);
            _ = list.Handle;
            Assert.DoesNotContain(list.Controls.Cast<Control>(),
                control => control.GetType().Name == "Direct3DOverlay");
            Assert.False(list.Direct3DRenderingActive);

            // Finishing startup activates the saved choice without requiring
            // the user to toggle the DirectX setting again.
            list.DeferDirect3DForStartup(false);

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

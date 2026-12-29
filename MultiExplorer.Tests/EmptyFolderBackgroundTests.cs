using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Vortice.Direct3D11;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class EmptyFolderBackgroundTests
{
    [Theory]
    [InlineData(ApplicationTheme.Dark, false, 4u)]
    [InlineData(ApplicationTheme.Dark, true, 4u)]
    [InlineData(ApplicationTheme.Dark, false, 6u)]
    [InlineData(ApplicationTheme.Dark, true, 6u)]
    [InlineData(ApplicationTheme.Light, false, 6u)]
    public async Task NavigatingIntoEmptyFolder_PaintsTheApplicationCanvas(
        ApplicationTheme theme, bool directX, uint viewMode)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.EmptyBackground.");
        DirectoryInfo empty = root.CreateSubdirectory("empty");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                ThemeManager.SetCurrent(theme);
                try
                {
                    using var pane = new PanelView { Dock = DockStyle.Fill };
                    form.Controls.Add(pane);
                    pane.ApplyTheme();
                    pane.SetDirect3DRendering(directX);
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    pane.InitialBrowserReady += (_, _) => ready.TrySetResult();
                    pane.Launch([root.FullName]);
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    var list = Field<ManagedDetailsListView>(pane, "_managedDetailsListView");
                    ExplorerHost host = pane.ActiveHost!;
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    while (!list.HasLoadedDirectory(root.FullName))
                        await Task.Delay(20, timeout.Token);
                    host.NavigateTo(empty.FullName);
                    while (!list.HasLoadedDirectory(empty.FullName))
                        await Task.Delay(20, timeout.Token);
                    host.SetViewMode(viewMode);
                    await Task.Delay(600, timeout.Token);

                    if (viewMode == 4)
                    {
                        Assert.True(list.Visible);
                        Assert.Empty(list.Items.Cast<ListViewItem>());
                        Assert.Equal(ThemeManager.Window, list.BackColor);
                        if (directX)
                        {
                            while (!list.Direct3DRenderingActive)
                                await Task.Delay(20, timeout.Token);
                            var surface = Field<Control>(list, "_direct3DOverlay");
                            surface.Invalidate();
                            surface.Update();
                            surface.Invalidate();
                            surface.Update();
                            Assert.Equal(ThemeManager.Window.ToArgb(), ReadGpuPixel(surface).ToArgb());
                        }
                        else
                        {
                            using var image = Capture(list.Handle, list.ClientSize);
                            Assert.Equal(ThemeManager.Window.ToArgb(), DominantColor(image));
                        }
                    }
                    else
                    {
                        Assert.False(list.Visible);
                        var browser = Field<BrowserThread>(host, "_browserThread");
                        await browser.InvokeAsync(() =>
                        {
                            IntPtr view = Find(Find(browser.Handle, "SHELLDLL_DefView"), "DirectUIHWND");
                            Assert.NotEqual(IntPtr.Zero, view);
                            Assert.True(NativeMethods.GetClientRect(view, out var bounds));
                            using var image = Capture(view, new Size(bounds.Right, bounds.Bottom));
                            Assert.Equal(ThemeManager.Window.ToArgb(), DominantColor(image));
                        });
                    }
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(empty.FullName);
            DirectorySnapshotCache.Invalidate(root.FullName);
            root.Delete(recursive: true);
        }
    }

    private static Bitmap Capture(IntPtr window, Size size)
    {
        var image = new Bitmap(size.Width, size.Height);
        using Graphics graphics = Graphics.FromImage(image);
        IntPtr dc = graphics.GetHdc();
        try { Assert.True(PrintWindow(window, dc, 3)); }
        finally { graphics.ReleaseHdc(dc); }
        return image;
    }

    private static int DominantColor(Bitmap image)
    {
        var colors = new Dictionary<int, int>();
        for (int y = image.Height / 3; y < image.Height; y += 4)
            for (int x = 0; x < image.Width; x += 4)
            {
                int color = image.GetPixel(x, y).ToArgb();
                colors[color] = colors.GetValueOrDefault(color) + 1;
            }
        return colors.MaxBy(pair => pair.Value).Key;
    }

    private static Color ReadGpuPixel(Control surface)
    {
        var renderer = Field<Direct3DPaneRenderer>(surface, "_renderer");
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
        context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None,
            out MappedSubresource mapped).CheckError();
        try
        {
            IntPtr pixel = IntPtr.Add(mapped.DataPointer,
                checked((int)(mapped.RowPitch * (description.Height / 2) + description.Width / 2 * 4)));
            return Color.FromArgb(255, Marshal.ReadByte(pixel, 2), Marshal.ReadByte(pixel, 1), Marshal.ReadByte(pixel));
        }
        finally { context.Unmap(staging, 0); }
    }

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static IntPtr Find(IntPtr root, string windowClass)
    {
        IntPtr found = IntPtr.Zero;
        NativeMethods.EnumChildWindows(root, (child, _) =>
        {
            var name = new StringBuilder(64);
            NativeMethods.GetClassName(child, name, name.Capacity);
            if (name.ToString() != windowClass) return true;
            found = child;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
}

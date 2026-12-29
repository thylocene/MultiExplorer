using System.Runtime.InteropServices;
using System.Reflection;
using Vortice.Direct3D11;

namespace MultiExplorer.Tests;

public sealed class Direct3DRenameTests
{
    public static IEnumerable<object[]> DrawingCases =>
        new[] { 96, 144, 192, 240 }.SelectMany(dpi => new[] { false, true }
            .SelectMany(virtualRows => new[] { false, true }
                .Select(directory => new object[] { dpi, virtualRows, directory })));

    [Theory]
    [MemberData(nameof(DrawingCases))]
    public async Task InlineRename_KeepsUneditedFieldPixelsAndEditorOnTop(
        int dpi, bool virtualRows, bool directory)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RenameDrawing.");
        string original = Path.Combine(folder.FullName, directory ? "original folder" : "original.txt");
        if (directory) Directory.CreateDirectory(original);
        else await File.WriteAllTextAsync(original, "rename drawing");
        try
        {
            for (int index = 0; index < (virtualRows ? 520 : 20); index++)
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, $"z-{index:D4}.txt"), "fields");
            await RunOnStaFormAsync(async form =>
            {
                form.ClientSize = new Size(1000 * dpi / 96, 400 * dpi / 96);
                using var font = new Font("Segoe UI", 9f * dpi / 96);
                using var list = new ManagedDetailsListView
                {
                    Dock = DockStyle.Fill, CheckBoxes = directory && !virtualRows,
                };
                form.Controls.Add(list);
                typeof(Control).GetField("_deviceDpi", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(list, dpi);
                list.Font = font;
                foreach (ColumnHeader column in list.Columns)
                    column.Width = column.Width * dpi / 96;
                list.SetDirect3DRendering(true);
                list.ShowDirectory(folder.FullName, showHiddenItems: true);
                await WaitUntilAsync(() => list.HasCompletedLoad(folder.FullName)
                    && list.Direct3DRenderingActive);
                list.Items[0].Selected = true;
                list.Items[0].Focused = true;
                list.Focus();
                list.SetInputFocus(true);
                Control overlay = list.Controls.Cast<Control>().Single(
                    control => control.GetType().Name == "Direct3DOverlay");
                var renderer = (Direct3DPaneRenderer)overlay.GetType()
                    .GetField("_renderer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overlay)!;
                byte[] Paint(Direct3DScene scene)
                {
                    renderer.Render(scene);
                    renderer.Render(scene);
                    return ReadPixels(renderer, overlay.ClientSize.Width, overlay.ClientSize.Height);
                }
                Direct3DScene before = Assert.IsType<Direct3DScene>(list.BuildDirect3DScene(overlay.Bounds));
                byte[] originalPixels = Paint(before);
                if (directory) list.Items[0].BeginEdit();
                else list.BeginRename();
                IntPtr editor = GetEditor(list);
                Assert.NotEqual(IntPtr.Zero, editor);
                Assert.True(NativeMethods.IsWindowVisible(editor));
                Assert.True(list.Direct3DRenderingActive,
                    "F2 must keep the same renderer so other fields do not shift.");
                Assert.Equal(editor, NativeMethods.GetWindow(list.Handle, 5 /* GW_CHILD */));
                Direct3DScene editing = Assert.IsType<Direct3DScene>(list.BuildDirect3DScene(overlay.Bounds));
                Assert.Equal(before.Rows.Count, editing.Rows.Count);
                Assert.Equal(string.Empty, editing.Rows[0].Cells[0].Text);
                for (int row = 0; row < before.Rows.Count; row++)
                for (int column = 0; column < before.Rows[row].Cells.Count; column++)
                    if (row != 0 || column != 0)
                        Assert.Equal(before.Rows[row].Cells[column], editing.Rows[row].Cells[column]);
                byte[] editingPixels = Paint(editing);
                int width = overlay.ClientSize.Width;
                int height = overlay.ClientSize.Height;
                Direct3DRowScene editedRow = before.Rows[0];
                int nameRight = (int)Math.Ceiling(editedRow.Cells[0].RightEdge);
                for (int y = 0; y < height; y++)
                {
                    int left = y >= editedRow.Top && y < editedRow.Top + editedRow.Height ? nameRight : 0;
                    int offset = (y * width + left) * 4;
                    int bytes = (width - left) * 4;
                    Assert.True(originalPixels.AsSpan(offset, bytes).SequenceEqual(editingPixels.AsSpan(offset, bytes)),
                        $"Unedited field pixels changed on scanline {y} at {dpi} DPI.");
                }
                NativeMethods.SendMessageI(editor, 0x0100, (IntPtr)Keys.Escape, (IntPtr)1);
                await WaitUntilAsync(() => GetEditor(list) == IntPtr.Zero && list.Direct3DRenderingActive);
                Assert.Equal(originalPixels, Paint(Assert.IsType<Direct3DScene>(list.BuildDirect3DScene(overlay.Bounds))));
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    private static byte[] ReadPixels(Direct3DPaneRenderer renderer, int width, int height)
    {
        object Field(string name) => typeof(Direct3DPaneRenderer)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(renderer)!;
        var device = (ID3D11Device)Field("_device");
        var context = (ID3D11DeviceContext)Field("_deviceContext");
        var buffer = (ID3D11Texture2D)Field("_backBuffer");
        Texture2DDescription description = buffer.Description;
        // A clipped test window may not have painted its resized swap chain yet.
        // Fail with dimensions instead of reading beyond mapped GPU memory.
        Assert.Equal((uint)width, description.Width);
        Assert.Equal((uint)height, description.Height);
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
            Assert.True(mapped.RowPitch >= (uint)checked(width * 4));
            var pixels = new byte[width * height * 4];
            for (int row = 0; row < height; row++)
                Marshal.Copy(IntPtr.Add(mapped.DataPointer, checked((int)(row * mapped.RowPitch))),
                    pixels, row * width * 4, width * 4);
            return pixels;
        }
        finally { context.Unmap(staging, 0); }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task InlineRename_KeepsEditorVisibleAndRenderingStable(
        bool nativeRename, bool cancel, bool virtualRows)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.Direct3DRename.");
        string original = Path.Combine(folder.FullName, "original.txt");
        string destination = Path.Combine(folder.FullName, "renamed file.txt");
        await File.WriteAllTextAsync(original, "rename test");
        try
        {
            if (virtualRows)
                for (int index = 0; index < 520; index++)
                    await File.WriteAllTextAsync(Path.Combine(folder.FullName, $"z-{index:D4}.txt"), "");
            await RunOnStaFormAsync(async form =>
            {
                using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
                form.Controls.Add(list);
                list.SetDirect3DRendering(true);
                list.ShowDirectory(folder.FullName, showHiddenItems: true);
                await WaitUntilAsync(() => list.HasCompletedLoad(folder.FullName)
                    && list.Direct3DRenderingActive);
                Assert.Equal(virtualRows, list.VirtualMode);
                int renames = 0;
                list.RenameRequested += (_, e) =>
                {
                    Assert.Equal(original, e.Path);
                    Assert.Equal(Path.GetFileName(destination), e.NewName);
                    File.Move(e.Path, destination);
                    e.RenamedPath = destination;
                    renames++;
                };
                list.Items[0].Selected = true;
                list.Items[0].Focused = true;
                list.Focus();
                list.CommandRequested += (_, command) =>
                {
                    Assert.Equal(CommandBar.Cmd.Rename, command);
                    list.BeginRename();
                };
                if (nativeRename)
                    list.Items[0].BeginEdit(); // Native delayed-click rename bypasses BeginRename.
                else
                {
                    var key = Message.Create(list.Handle, 0x0100 /* WM_KEYDOWN */,
                        (IntPtr)Keys.F2, (IntPtr)1);
                    if (!list.PreProcessMessage(ref key))
                        NativeMethods.SendMessageI(key.HWnd, (uint)key.Msg, key.WParam, key.LParam);
                }

                IntPtr editor = GetEditor(list);
                Assert.NotEqual(IntPtr.Zero, editor);
                Assert.True(NativeMethods.IsWindowVisible(editor));
                Assert.True(list.Direct3DRenderingActive,
                    "The renderer must remain active underneath the native name editor.");
                list.Refresh();
                await Task.Delay(100);
                Assert.Equal(editor, GetEditor(list));
                Assert.True(list.Direct3DRenderingActive);
                long selection = NativeMethods.SendMessageI(editor,
                    0x00B0 /* EM_GETSEL */, IntPtr.Zero, IntPtr.Zero).ToInt64();
                Assert.Equal(0, (int)(selection & 0xFFFF));
                Assert.Equal("original".Length, (int)((selection >> 16) & 0xFFFF));

                IntPtr text = Marshal.StringToHGlobalUni(Path.GetFileName(destination));
                try { NativeMethods.SendMessageI(editor, 0x000C, IntPtr.Zero, text); }
                finally { Marshal.FreeHGlobal(text); }
                NativeMethods.SendMessageI(editor, 0x0100 /* WM_KEYDOWN */,
                    (IntPtr)(cancel ? Keys.Escape : Keys.Enter), (IntPtr)1);
                await WaitUntilAsync(() =>
                {
                    // Windows clips painting for this off-screen test window.
                    // Deliver the paint message a visible list would receive.
                    NativeMethods.SendMessageI(list.Handle, 0x000F /* WM_PAINT */,
                        IntPtr.Zero, IntPtr.Zero);
                    return GetEditor(list) == IntPtr.Zero && list.Direct3DRenderingActive
                        && list.SelectedPath == (cancel ? original : destination);
                }, () => $"Editor={GetEditor(list)}, Direct3D={list.Direct3DRenderingActive}, "
                    + $"Selection={list.SelectedPath}, Renames={renames}");
                Assert.Equal(cancel ? 0 : 1, renames);
                Assert.Equal(cancel, File.Exists(original));
                Assert.Equal(!cancel, File.Exists(destination));
                await WaitUntilAsync(() => list.VirtualMode == virtualRows);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedRename_LeavesRenderingAndSubsequentRenameWorking(bool nativeRename)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RejectedRename.");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "original.txt"), "rename test");
        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
                form.Controls.Add(list);
                list.SetDirect3DRendering(true);
                list.ShowDirectory(folder.FullName, showHiddenItems: true);
                await WaitUntilAsync(() => list.HasCompletedLoad(folder.FullName)
                    && list.Direct3DRenderingActive);
                list.Items[0].Selected = true;
                list.Items[0].Focused = true;
                bool reject = true;
                list.BeforeLabelEdit += (_, e) => e.CancelEdit = reject;
                if (nativeRename) list.Items[0].BeginEdit();
                else list.BeginRename();
                Assert.Equal(IntPtr.Zero, GetEditor(list));
                Assert.True(list.Direct3DRenderingActive);

                reject = false;
                list.BeginRename();
                Assert.NotEqual(IntPtr.Zero, GetEditor(list));
                Assert.True(list.Direct3DRenderingActive);
                NativeMethods.SendMessageI(GetEditor(list), 0x0100 /* WM_KEYDOWN */,
                    (IntPtr)Keys.Escape, (IntPtr)1);
                await WaitUntilAsync(() => GetEditor(list) == IntPtr.Zero
                    && list.Direct3DRenderingActive);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    private static IntPtr GetEditor(ManagedDetailsListView list) =>
        NativeMethods.SendMessageI(list.Handle, NativeMethods.LVM_GETEDITCONTROL,
            IntPtr.Zero, IntPtr.Zero);

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string>? state = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            while (!condition()) await Task.Delay(20, timeout.Token);
        }
        catch (OperationCanceledException ex)
        {
            throw new TimeoutException(state?.Invoke() ?? "The test condition was not reached.", ex);
        }
    }

    private static async Task RunOnStaFormAsync(Func<Form, Task> action)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form
                {
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-30000, -30000),
                    ClientSize = new Size(800, 400),
                    AutoScaleDimensions = new SizeF(96f, 96f),
                    AutoScaleMode = AutoScaleMode.Dpi,
                };
                form.Shown += async (_, _) =>
                {
                    try { await action(form); complete.TrySetResult(); }
                    catch (Exception ex) { complete.TrySetException(ex); }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { complete.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(45));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}

using System.Reflection;
using System.Runtime.InteropServices;
using Accessibility;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class NativeFileContextMenuTests
{
    [Fact]
    public async Task BothNativePanes_ReserveItemMenusForRowsWithASelection()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.NativeMenus.");
        string firstPath = Path.Combine(folder.FullName, "alpha.txt");
        await File.WriteAllTextAsync(firstPath, "alpha");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "bravo.txt"), "bravo");
        try
        {
            await RunFormAsync(async form =>
            {
                using var left = new ExplorerHost(folder.FullName)
                    { Bounds = new Rectangle(0, 0, 1200, 650) };
                using var right = new ExplorerHost(folder.FullName)
                    { Bounds = new Rectangle(1200, 0, 1200, 650) };
                form.Controls.AddRange([left, right]);
                foreach (ExplorerHost host in new[] { left, right })
                {
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    host.InitialNavigationCompleted += (_, _) => ready.TrySetResult();
                    host.LaunchExplorer();
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                    host.SetViewMode(4 /* FVM_DETAILS */);
                    host.SelectItemPath(firstPath);
                    await UntilAsync(() => host.GetSelectedFileSystemPathsSnapshot().Count == 1);
                    var thread = Field<BrowserThread>(host, "_browserThread");
                    IntPtr viewWindow = IntPtr.Zero;
                    Point row = default, header = default, blankHeader = default, background = default;
                    await thread.InvokeAsync(() =>
                    {
                        IntPtr defView = FindWindow(host.Handle, "SHELLDLL_DefView");
                        viewWindow = FindWindow(defView, "DirectUIHWND");
                        Assert.NotEqual(IntPtr.Zero, viewWindow);
                        Rectangle[] columns = NativeDetailsSeparatorHook.ReadHeaderColumns(viewWindow, out Rectangle viewport);
                        Assert.NotEmpty(columns);
                        var origin = new NativeMethods.POINT();
                        Assert.True(NativeMethods.ClientToScreen(viewWindow, ref origin));
                        int headerY = origin.y + columns[0].Top + columns[0].Height / 2;
                        header = new Point(origin.x + columns[0].Left + 20, headerY);
                        int lastColumnRight = columns.Max(column => column.Right);
                        Assert.True(lastColumnRight + 10 < viewport.Right,
                            "The native view must include empty header space for this regression.");
                        blankHeader = new Point(origin.x + lastColumnRight + 5, headerY);
                        background = new Point(origin.x + viewport.Width / 2, origin.y + viewport.Bottom - 30);
                        row = ReadFirstRowPoint(viewWindow);
                        Assert.True(ExplorerHost.IsFileItemAtScreenPoint(viewWindow, row), DescribeHit(viewWindow, row));
                        Assert.False(ExplorerHost.IsFileItemAtScreenPoint(viewWindow, header));
                        Assert.False(ExplorerHost.IsFileItemAtScreenPoint(viewWindow, blankHeader));
                        Assert.False(ExplorerHost.IsFileItemAtScreenPoint(viewWindow, background));
                    });

                    var requests = new List<FileContextMenuEventArgs>();
                    host.FileContextMenuRequested += (_, request) => requests.Add(request);
                    foreach (Point point in new[] { header, blankHeader, background })
                    {
                        await thread.InvokeAsync(() =>
                        {
                            // All clicks on the file list area are handled by the
                            // app's context menu (Picture Mode, icons, checkmarks).
                            Assert.True(FilterContextMenu(host, viewWindow, point));
                            var client = new NativeMethods.POINT(point.X, point.Y);
                            Assert.True(NativeMethods.ScreenToClient(viewWindow, ref client));
                            var mouseUp = Message.Create(viewWindow, 0x0205, IntPtr.Zero,
                                Pack(new Point(client.x, client.y)));
                            Assert.True(host.PreFilterMessage(ref mouseUp));
                        });
                    }
                    // Each non-item click raises one event with an empty path list.
                    await UntilAsync(() => requests.Count == 3);
                    Assert.Equal(3, requests.Count);
                    Assert.All(requests, r => Assert.Empty(r.Paths));

                    await thread.InvokeAsync(() => Assert.True(FilterContextMenu(host, viewWindow, row)));
                    await UntilAsync(() => requests.Count == 4);
                    Assert.Equal([firstPath], requests[3].Paths);

                    host.SelectNone();
                    await UntilAsync(() => host.GetSelectedFileSystemPathsSnapshot().Count == 0);
                    host.InvertSelection();
                    await UntilAsync(() => host.GetSelectedFileSystemPathsSnapshot().Count == 2);
                    await thread.InvokeAsync(() => Assert.True(FilterContextMenu(host, viewWindow, row)));
                    await UntilAsync(() => requests.Count == 5);
                    Assert.Equal(2, requests[4].Paths.Count);
                    await thread.InvokeAsync(() => Assert.True(FilterContextMenu(host, viewWindow, null)));
                    await UntilAsync(() => requests.Count == 6);
                    Assert.Equal(2, requests[5].Paths.Count);

                    host.SelectItemPath(firstPath);
                    await UntilAsync(() => host.GetSelectedFileSystemPathsSnapshot().Count == 1);
                    host.SelectNone();
                    await UntilAsync(() => host.GetSelectedFileSystemPathsSnapshot().Count == 0);
                    Assert.Equal(firstPath, host.GetSelectedItemPath()); // Focus remains without selection.
                    await thread.InvokeAsync(() =>
                    {
                        Assert.True(FilterContextMenu(host, viewWindow, background));
                        Assert.True(FilterContextMenu(host, viewWindow, row));
                        Assert.True(FilterContextMenu(host, viewWindow, null));
                    });
                    await UntilAsync(() => requests.Count == 9);
                    Assert.Equal(9, requests.Count);
                }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    private static bool FilterContextMenu(ExplorerHost host, IntPtr window, Point? point)
    {
        var message = Message.Create(window, NativeMethods.WM_CONTEXTMENU, window,
            point is { } location ? Pack(location) : (IntPtr)(-1));
        return host.PreFilterMessage(ref message);
    }

    private static IntPtr Pack(Point point) =>
        (IntPtr)unchecked((int)((ushort)point.X | ((uint)(ushort)point.Y << 16)));

    private static string DescribeHit(IntPtr window, Point point)
    {
        Guid iid = typeof(IAccessible).GUID;
        Marshal.ThrowExceptionForHR(NativeMethods.AccessibleObjectFromWindow(window, -4, ref iid, out IntPtr pointer));
        try
        {
            var view = (IAccessible)Marshal.GetObjectForIUnknown(pointer);
            object hit = view.accHitTest(point.X, point.Y);
            var target = hit as IAccessible ?? view;
            int id = hit is int childId ? childId : 0;
            string result = $"Point={point}; Hit={hit ?? "null"}";
            for (int depth = 0; depth < 6; depth++)
            {
                result += $"; Name={target.get_accName(id)}, Role={target.get_accRole(id)}";
                if (target.accParent is not IAccessible parent) break;
                target = parent;
                id = 0;
            }
            return result;
        }
        finally { Marshal.Release(pointer); }
    }

    private static Point ReadFirstRowPoint(IntPtr window)
    {
        Guid iid = typeof(IAccessible).GUID;
        Marshal.ThrowExceptionForHR(NativeMethods.AccessibleObjectFromWindow(window, -4, ref iid, out IntPtr pointer));
        try
        {
            var view = (IAccessible)Marshal.GetObjectForIUnknown(pointer);
            var children = new object[view.accChildCount];
            Marshal.ThrowExceptionForHR(AccessibleChildren(view, 0, children.Length, children, out int count));
            for (int index = 0; index < count; index++)
            {
                var child = children[index] as IAccessible ?? view;
                int id = children[index] is int childId ? childId : 0;
                if (Convert.ToInt32(child.get_accRole(id)) != (int)AccessibleRole.ListItem) continue;
                child.accLocation(out int x, out int y, out int width, out int height, id);
                return new Point(x + Math.Min(30, width / 2), y + height / 2);
            }
            throw new InvalidOperationException("The native view did not expose a file row.");
        }
        finally { Marshal.Release(pointer); }
    }

    private static IntPtr FindWindow(IntPtr root, string className) =>
        (IntPtr)typeof(ExplorerHost).GetMethod("FindDescendant", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [root, className])!;

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(40, timeout.Token);
    }

    private static async Task RunFormAsync(Func<Form, Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Exception? failure = null;
            try
            {
                Application.EnableVisualStyles();
                using var form = new Form
                {
                    ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    Location = new Point(-28000, -28000), ClientSize = new Size(2400, 650),
                    AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                };
                form.Shown += async (_, _) =>
                {
                    try { await action(form); }
                    catch (Exception ex) { failure = ex; }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { failure = ex; }
            if (failure is null) completion.TrySetResult();
            else completion.TrySetException(failure);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible accessible, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int obtained);
}

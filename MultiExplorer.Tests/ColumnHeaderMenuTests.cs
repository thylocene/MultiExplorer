using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ColumnHeaderMenuTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task HeaderMenu_OffersExplorerCommandsAndUpdatesTheDisplayedColumns()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.HeaderMenu.");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, new string('W', 100) + ".txt"), "test");
        try
        {
            await RunFormAsync(async form =>
            {
                using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
                form.Controls.Add(list);
                list.ShowDirectory(folder.FullName, showHiddenItems: false);
                await UntilAsync(() => list.HasCompletedLoad(folder.FullName));
                list.SetColumnDisplayOrder(["Name", "Type", "Size", "DateModified"]);

                IntPtr menu = NativeMethods.CreatePopupMenu();
                try
                {
                    Dictionary<int, Action> commands = Populate(list, menu, 0);
                    string[] labels = ReadLabels(menu);
                    Assert.Equal(["Size Column to Fit", "Size All Columns to Fit", "", "Name",
                        "Date modified", "Type", "Size", "Date created", "Authors", "Tags", "Title", "", "More..."], labels);
                    Assert.Equal(0x9u, GetMenuState(menu, 3, NativeMethods.MF_BYPOSITION) & 0x9u);
                    Assert.Equal(0x8u, GetMenuState(menu, 4, NativeMethods.MF_BYPOSITION) & 0x9u);
                    Assert.Equal(0u, GetMenuState(menu, 7, NativeMethods.MF_BYPOSITION) & 0x9u);

                    int[] before = list.Columns.Cast<ColumnHeader>().Select(column => column.Width).ToArray();
                    commands[(int)GetMenuItemID(menu, 0)]();
                    Assert.True(list.Columns[0].Width > before[0]);
                    Assert.Equal(before.Skip(1), list.Columns.Cast<ColumnHeader>().Skip(1).Select(column => column.Width));
                    list.Columns[1].Width = 25;
                    commands[(int)GetMenuItemID(menu, 1)]();
                    Assert.True(list.Columns[1].Width > 25);
                    Assert.Equal(["Name", "Type", "Size", "DateModified"], ListViewColumnOrder.Capture(list));

                    commands[(int)GetMenuItemID(menu, 7)](); // Date created
                    await UntilAsync(() => list.HasCompletedLoad(folder.FullName));
                    Assert.Contains(list.VisibleColumnDefinitions, column => column.Id == "DateCreated");
                    commands[(int)GetMenuItemID(menu, 8)](); // Authors
                    await UntilAsync(() => list.HasCompletedLoad(folder.FullName));
                    Assert.Contains(list.VisibleColumnDefinitions, column => column.Id == "System.Author");
                    commands[(int)GetMenuItemID(menu, 5)](); // Hide Type
                    await UntilAsync(() => list.HasCompletedLoad(folder.FullName));
                    Assert.DoesNotContain(list.VisibleColumnDefinitions, column => column.Id == "Type");

                    commands[(int)GetMenuItemID(menu, 12)](); // More opens the full catalogue.
                    var popup = (ToolStripDropDown)typeof(ManagedDetailsListView)
                        .GetField("_columnChooserPopup", PrivateInstance)!.GetValue(list)!;
                    Assert.NotNull(popup);
                    Assert.True(popup.Visible);
                    popup.Close();
                }
                finally { NativeMethods.DestroyMenu(menu); }

                menu = NativeMethods.CreatePopupMenu();
                try
                {
                    Populate(list, menu, -1);
                    Assert.Equal("Size All Columns to Fit", ReadLabels(menu)[0]);
                    Assert.DoesNotContain("Size Column to Fit", ReadLabels(menu));
                }
                finally { NativeMethods.DestroyMenu(menu); }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(ApplicationTheme.Light)]
    [InlineData(ApplicationTheme.Dark)]
    public async Task HeaderRightClick_OpensANativeMenuInsteadOfTheFullPicker(ApplicationTheme theme)
    {
        ApplicationTheme previous = ThemeManager.Current;
        try
        {
            await RunFormAsync(async form =>
            {
                ThemeManager.SetCurrent(theme);
                using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
                form.Controls.Add(list);
                list.ApplyTheme();
                IntPtr header = NativeMethods.SendMessageI(list.Handle, NativeMethods.LVM_GETHEADER,
                    IntPtr.Zero, IntPtr.Zero);
                Assert.NotEqual(IntPtr.Zero, header);
                var point = new NativeMethods.POINT(20, 10);
                Assert.True(NativeMethods.ClientToScreen(header, ref point));
                using var observer = new MenuObserver(list.Handle);
                var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var timer = new System.Windows.Forms.Timer { Interval = 50 };
                timer.Tick += (_, _) =>
                {
                    if (observer.Menu == IntPtr.Zero) return;
                    try
                    {
                        Assert.Equal("Size Column to Fit", ReadLabels(observer.Menu)[0]);
                        Assert.Null(typeof(ManagedDetailsListView).GetField("_columnChooserPopup", PrivateInstance)!
                            .GetValue(list));
                        completed.TrySetResult();
                    }
                    catch (Exception ex) { completed.TrySetException(ex); }
                    finally { timer.Stop(); EndMenu(); }
                };
                timer.Start();
                NativeMethods.SendMessageI(header, NativeMethods.WM_CONTEXTMENU, header,
                    (IntPtr)unchecked((int)((ushort)point.x | ((uint)(ushort)point.y << 16))));
                await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            });
        }
        finally { ThemeManager.SetCurrent(previous); }
    }

    private sealed class MenuObserver : NativeWindow, IDisposable
    {
        internal IntPtr Menu { get; private set; }
        internal MenuObserver(IntPtr owner) => AssignHandle(owner);
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0117 /* WM_INITMENUPOPUP */) Menu = message.WParam;
            base.WndProc(ref message);
        }
        public void Dispose() => ReleaseHandle();
    }

    private static Dictionary<int, Action> Populate(ManagedDetailsListView list, IntPtr menu, int column) =>
        (Dictionary<int, Action>)typeof(ManagedDetailsListView)
            .GetMethod("PopulateHeaderContextMenu", PrivateInstance)!.Invoke(list, [menu, column, new Point(50, 50)])!;

    private static string[] ReadLabels(IntPtr menu) => Enumerable.Range(0, NativeMethods.GetMenuItemCount(menu))
        .Select(index =>
        {
            var text = new StringBuilder(128);
            NativeMethods.GetMenuString(menu, (uint)index, text, text.Capacity, NativeMethods.MF_BYPOSITION);
            return text.ToString();
        }).ToArray();

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(30, timeout.Token);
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
                    Location = new Point(-28000, -28000), ClientSize = new Size(1000, 650),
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
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [DllImport("user32.dll")]
    private static extern uint GetMenuState(IntPtr menu, uint id, uint flags);
    [DllImport("user32.dll")]
    private static extern uint GetMenuItemID(IntPtr menu, int position);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndMenu();
}

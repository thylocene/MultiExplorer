using System.Reflection;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class PaneSplitterRedrawTests(ITestOutputHelper output)
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false, 1F)]
    [InlineData(true, 1F)]
    [InlineData(false, 1.5F)]
    [InlineData(true, 2F)]
    [InlineData(false, 2.5F)]
    public Task DraggingDivider_PaintsBothPaneHeadersBeforeNextInputAsync(bool dark, float scale) => OnStaAsync(() =>
    {
        ApplicationTheme previous = ThemeManager.Current;
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.Splitter.");
        ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
        var settings = new AppSettings
        {
            LeftPanelPath = folder.FullName, RightPanelPath = folder.FullName,
            LeftPanelTabs = [folder.FullName], RightPanelTabs = [folder.FullName],
            WindowWidth = 1800, WindowHeight = 700, MinimizeToTray = false,
            SplitterPositionVersion = AppSettings.CurrentSplitterPositionVersion,
            SplitterRatio = .5, ShowWindowVk = (int)Keys.F23,
            ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
        };
        using var form = new MainForm(settings, startInSystemTray: false, startupFolder: null,
            synchronizeStartupRegistration: static () => Task.CompletedTask,
            saveSettings: static _ => { });
        try
        {
            // Exercise the real pane hierarchy without launching Shell views,
            // enumerating folders or changing the user's saved settings.
            SetField(form, "_explorerPanelsLaunched", true);
            form.ShowInTaskbar = false;
            form.Load += (_, _) => form.Location = new Point(-32000, -32000);
            form.Show();
            form.Opacity = 1;
            GetField<System.Windows.Forms.Timer>(form, "_pathPollTimer").Stop();
            form.ClientSize = new Size((int)(1800 * scale), (int)(700 * scale));
            PanelView left = GetField<PanelView>(form, "_leftPanel");
            PanelView right = GetField<PanelView>(form, "_rightPanel");
            var splitter = GetField<SplitterBar>(form, "_splitterBar");
            Panel layout = GetField<Panel>(form, "_layoutPanel");
            foreach (PanelView pane in new[] { left, right })
            {
                pane.Scale(new SizeF(scale, scale));
                pane.SetFocusIndicator(ReferenceEquals(pane, right));
                GetField<TabBar>(pane, "_tabBar").SetTabs(
                    ["scripts", "build", "books", "work", "active"],
                    ["scripts", "build", "books", "work", "active"], 4);
            }
            Invoke(form, "ApplyLayout");
            Application.DoEvents();
            NativeMethods.RedrawWindow(layout.Handle, IntPtr.Zero, IntPtr.Zero,
                NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE | NativeMethods.RDW_ALLCHILDREN | NativeMethods.RDW_UPDATENOW);
            Control[] headers = [
                GetField<TabBar>(left, "_tabBar"), GetField<PathBar>(left, "_pathBar"), GetField<CommandBar>(left, "_commandBar"),
                GetField<TabBar>(right, "_tabBar"), GetField<PathBar>(right, "_pathBar"), GetField<CommandBar>(right, "_commandBar"),
            ];
            PaintProbe[] probes = headers.Select(control => new PaintProbe(control)).ToArray();
            try
            {
                foreach (double ratio in new[] { .4, .6, .45, .55, .4, .6 })
                {
                    foreach (PaintProbe probe in probes) probe.Count = 0;
                    int position = MainForm.SplitterLeftFromRatio(ratio, layout.Width);
                    // No DoEvents/Refresh between input messages: WM_PAINT must
                    // not wait behind a continuous stream of mouse movements.
                    Invoke(form, "OnSplitterDragMoved", splitter, position);
                    output.WriteLine($"Divider {position}: paints [{string.Join(",", probes.Select(probe => probe.Count))}].");
                    Assert.Equal(position, splitter.Left);
                    Assert.Equal(left.Right, splitter.Left);
                    Assert.Equal(splitter.Right, right.Left);
                    Assert.Equal(layout.ClientSize.Width, right.Right);
                    for (int index = 0; index < probes.Length; index++)
                        Assert.True(probes[index].Count > 0,
                            $"Pane {(index < 3 ? "left" : "right")} {headers[index].GetType().Name} still awaits painting after divider movement.");
                    Assert.Equal(4, GetField<int>(GetField<TabBar>(left, "_tabBar"), "_active"));
                    Assert.Equal(4, GetField<int>(GetField<TabBar>(right, "_tabBar"), "_active"));
                }
                foreach (PaintProbe probe in probes) probe.Count = 0;
                Invoke(form, "OnSplitterDragMoved", splitter, splitter.Left);
                Assert.All(probes, probe => Assert.Equal(0, probe.Count));
            }
            finally { foreach (PaintProbe probe in probes) probe.Dispose(); }
        }
        finally
        {
            GetField<System.Windows.Forms.Timer>(form, "_pathPollTimer").Dispose();
            GetField<System.Windows.Forms.Timer>(form, "_statusClearTimer").Dispose();
            GetField<NotifyIcon>(form, "_trayIcon").Dispose();
            GetField<ContextMenuStrip>(form, "_trayMenu").Dispose();
            AppLog.MessageLogged -= (Action<LogEntry>)Delegate.CreateDelegate(typeof(Action<LogEntry>), form,
                typeof(MainForm).GetMethod("OnLogMessage", PrivateInstance)!);
            Application.RemoveMessageFilter(form);
            ThemeManager.SetCurrent(previous);
            folder.Delete();
        }
    });

    private sealed class PaintProbe : NativeWindow, IDisposable
    {
        internal int Count { get; set; }
        internal PaintProbe(Control control) => AssignHandle(control.Handle);
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x000F /* WM_PAINT */) Count++;
            base.WndProc(ref message);
        }
        public void Dispose() => ReleaseHandle();
    }

    private static T GetField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, PrivateInstance)!.GetValue(instance)!;
    private static void SetField(object instance, string name, object value) =>
        instance.GetType().GetField(name, PrivateInstance)!.SetValue(instance, value);
    private static void Invoke(object instance, string name, params object[] arguments) =>
        instance.GetType().GetMethod(name, PrivateInstance)!.Invoke(instance, arguments);
    private static Task OnStaAsync(Action action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completed.SetResult(); }
            catch (Exception ex) { completed.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}

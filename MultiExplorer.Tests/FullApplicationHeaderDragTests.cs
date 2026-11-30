using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class FullApplicationHeaderDragTests(ITestOutputHelper output)
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealMainWindow_RepeatedHeaderDragsSurviveSavedSettingsAndRefresh(bool queuedInput)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.FullHeaderDrag.");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "alpha.txt"), "alpha");
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "bravo.txt"), "bravo");
            await RunMainWindowAsync(folder.FullName, async (form, settings, saves, trace) =>
            {
                PanelView left = GetField<PanelView>(form, "_leftPanel");
                PanelView right = GetField<PanelView>(form, "_rightPanel");
                await WaitUntilAsync(() => !left.IsInitialLoading && !right.IsInitialLoading
                    && left.CurrentPath() == folder.FullName && right.CurrentPath() == folder.FullName);
                left.ExecuteCommand(CommandBar.Cmd.ViewDetails);
                var details = GetField<ManagedDetailsListView>(left, "_managedDetailsListView");
                await WaitUntilAsync(() => details.Visible && details.HasCompletedLoad(folder.FullName)
                    && details.Items.Count == 2);
                Assert.True(Application.RenderWithVisualStyles,
                    "This regression must exercise themed common controls, as Program.RunUi does.");
                trace.AppendLine($"Themed={Application.RenderWithVisualStyles}; MainDpi={form.DeviceDpi}; "
                    + $"ListDpi={details.DeviceDpi}; Queued={queuedInput}");

                int pollCount = 0;
                GetField<System.Windows.Forms.Timer>(form, "_pathPollTimer").Tick += (_, _) => pollCount++;
                int managedCommits = 0;
                details.ColumnOrderChanged += (_, _) => managedCommits++;
                await DragAsync(details, logicalColumn: 2, destinationDisplayIndex: 1,
                    queuedInput, trace, () => settings.LeftDetailsColumnOrder);
                Assert.Equal(1, managedCommits);
                Assert.Equal(["Name", "Type", "DateModified", "Size"], settings.LeftDetailsColumnOrder);
                Assert.Contains(saves, save => save.SequenceEqual(settings.LeftDetailsColumnOrder));

                // Allow the real main-window polling callback and native pane messages
                // to run between gestures, instead of only pumping an isolated ListView.
                int pollsAtDrop = pollCount;
                await WaitUntilAsync(() => pollCount > pollsAtDrop);
                await DragAsync(details, logicalColumn: 2, destinationDisplayIndex: 3,
                    queuedInput, trace, () => settings.LeftDetailsColumnOrder);
                await Task.Delay(120);
                await DragAsync(details, logicalColumn: 1, destinationDisplayIndex: 3,
                    queuedInput, trace, () => settings.LeftDetailsColumnOrder);
                Assert.Equal(3, managedCommits);

                GetField<TextBox>(left, "_filterTextBox").Text = ".txt";
                ListView filtered = GetField<ListView>(left, "_filterListView");
                await WaitUntilAsync(() => filtered.Visible && filtered.Items.Count == 2);
                await DragAsync(filtered, logicalColumn: 1, destinationDisplayIndex: 1,
                    queuedInput, trace, () => settings.LeftDetailsColumnOrder);
                await Task.Delay(120);
                await DragAsync(filtered, logicalColumn: 1, destinationDisplayIndex: 3,
                    queuedInput, trace, () => settings.LeftDetailsColumnOrder);
                Assert.Equal(["Name", "Size", "Type", "DateModified"], settings.LeftDetailsColumnOrder);
                Assert.Empty(settings.RightDetailsColumnOrder);
            });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static async Task DragAsync(ListView list, int logicalColumn, int destinationDisplayIndex,
        bool queuedInput, StringBuilder trace, Func<IReadOnlyList<string>> persistedOrder)
    {
        var feedback = list is ManagedDetailsListView
            ? GetField<ListViewHeaderDragFeedback>(list, "_columnDragFeedback")
            : (ListViewHeaderDragFeedback)list.GetType().GetProperty("DragFeedback", PrivateInstance)!
                .GetValue(list)!;
        ColumnHeader column = list.Columns[logicalColumn];
        ColumnHeader destination = list.Columns.Cast<ColumnHeader>()
            .Single(header => header.DisplayIndex == destinationDisplayIndex);
        Rectangle sourceBounds = GetHeaderBounds(list, logicalColumn);
        Rectangle destinationBounds = GetHeaderBounds(list, destination.Index);
        Point source = new(sourceBounds.Left + sourceBounds.Width / 2,
            sourceBounds.Top + sourceBounds.Height / 2);
        Point target = new(destinationDisplayIndex < column.DisplayIndex
            ? destinationBounds.Left + 6 : destinationBounds.Right - 6, source.Y);
        string[] priorSaved = persistedOrder().ToArray();
        var expected = ColumnReorderNativeInput.GetNativeOrder(list).ToList();
        string movedId = expected[column.DisplayIndex];
        expected.RemoveAt(column.DisplayIndex);
        expected.Insert(destinationDisplayIndex, movedId);
        IntPtr header = GetHeader(list);
        trace.AppendLine($"Begin {movedId} {column.DisplayIndex}->{destinationDisplayIndex}: "
            + Describe(list, feedback, source));

        await MouseAsync(list, header, 0x0200, source, leftDown: false, queuedInput);
        await MouseAsync(list, header, 0x0201, source, leftDown: true, queuedInput);
        GuiThreadInfo pressedState = ReadGuiThreadInfo(list);
        int direction = Math.Sign(target.X - source.X);
        int threshold = Math.Max((int)Math.Round(4 * list.DeviceDpi / 96f),
            (SystemInformation.DragSize.Width + 1) / 2);
        for (int x = source.X + direction; x != target.X + direction; x += direction)
        {
            await MouseAsync(list, header, 0x0200, new Point(x, source.Y), leftDown: true, queuedInput);
            AssertDragDidNotActivatePopup(list, feedback, pressedState, trace);
            if (Math.Abs(x - source.X) >= threshold && feedback.DraggedColumnIndex != logicalColumn)
            {
                trace.AppendLine($"Lost drag after {Math.Abs(x - source.X)}px: {Describe(list, feedback)}");
                Assert.Fail(trace.ToString());
            }
            if (Math.Abs(x - source.X) >= threshold)
            {
                Assert.Equal(GetHeader(list), GetCapture());
                Assert.Equal(GetHeader(list), ReadGuiThreadInfo(list).Capture);
            }
        }

        Assert.Equal(expected, ColumnReorderNativeInput.GetNativeOrder(list));
        Assert.Equal(priorSaved, persistedOrder());
        Assert.True((GetOptionalField(feedback, "_dragWindow") as Form)?.Visible ?? false,
            "The full-window test must show the actual floating header. " + Describe(list, feedback));
        await MouseAsync(list, header, 0x0202, target, leftDown: false, queuedInput);
        AssertDragDidNotActivatePopup(list, feedback, pressedState, trace);
        await Task.Delay(120);
        trace.AppendLine("Drop: " + Describe(list, feedback));
        Assert.Equal(-1, feedback.DraggedColumnIndex);
        Assert.Equal(expected, persistedOrder());
        Assert.Null(GetOptionalField(feedback, "_candidate"));
        Assert.False(GetField<bool>(feedback, "_ownsCapture"));
        Assert.False(GetField<bool>(feedback, "_messageFilterInstalled"));
        Assert.NotEqual(GetHeader(list), GetCapture());
        Assert.Equal(GetHeader(list), GetField<NativeWindow>(feedback, "_header").Handle);
        Assert.False((GetOptionalField(feedback, "_dragWindow") as Form)?.Visible ?? false);
        await MouseAsync(list, GetHeader(list), 0x0200, target, leftDown: false, queuedInput);
    }

    private static async Task MouseAsync(Control owner, IntPtr window, uint message, Point point,
        bool leftDown, bool queuedInput)
    {
        IntPtr position = (IntPtr)((ushort)point.X | ((int)(ushort)point.Y << 16));
        IntPtr buttons = leftDown ? (IntPtr)1 : IntPtr.Zero;
        if (queuedInput)
            Assert.True(NativeMethods.PostMessage(window, message, buttons, position));
        else
            NativeMethods.SendMessageI(window, message, buttons, position);
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.BeginInvoke((System.Windows.Forms.MethodInvoker)(() => drained.TrySetResult()));
        await drained.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private async Task RunMainWindowAsync(string folder,
        Func<MainForm, AppSettings, List<string[]>, StringBuilder, Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var trace = new StringBuilder();
        var thread = new Thread(() =>
        {
            IntPtr previousDpi = SetThreadDpiAwarenessContext((IntPtr)(-4)); // PER_MONITOR_AWARE_V2
            ApplicationTheme previousTheme = ThemeManager.Current;
            try
            {
                Application.EnableVisualStyles();
                ThemeManager.SetCurrent(ApplicationTheme.Light);
                Rectangle workArea = Screen.PrimaryScreen?.WorkingArea ?? Screen.AllScreens[0].WorkingArea;
                var settings = new AppSettings
                {
                    LeftPanelPath = folder,
                    RightPanelPath = folder,
                    LeftPanelTabs = [folder],
                    RightPanelTabs = [folder],
                    WindowX = workArea.Left + 16,
                    WindowY = workArea.Top + 16,
                    WindowWidth = Math.Min(1600, workArea.Width - 32),
                    WindowHeight = Math.Min(800, workArea.Height - 32),
                    SplitterPositionVersion = AppSettings.CurrentSplitterPositionVersion,
                    SplitterRatio = 0.75,
                    MinimizeToTray = false,
                    ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    ShowWindowVk = (int)Keys.F24,
                };
                var saves = new List<string[]>();
                using var form = new MainForm(settings, startInSystemTray: false, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask,
                    saveSettings: saved => saves.Add(saved.LeftDetailsColumnOrder.ToArray()));
                form.Deactivate += (_, _) => trace.AppendLine(
                    $"MainForm.Deactivate HWND=0x{form.Handle.ToInt64():X}\n{Environment.StackTrace}");
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        await action(form, settings, saves, trace);
                        completed.TrySetResult();
                    }
                    catch (Exception ex) { completed.TrySetException(ex); }
                    finally { Application.ExitThread(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { completed.TrySetException(ex); }
            finally
            {
                ThemeManager.SetCurrent(previousTheme);
                if (previousDpi != IntPtr.Zero) SetThreadDpiAwarenessContext(previousDpi);
                exited.TrySetResult();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            Exception? failure = null;
            try { await completed.Task.WaitAsync(TimeSpan.FromSeconds(45)); }
            catch (Exception ex) { failure = ex; }
            try { await exited.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception ex) { failure ??= ex; }
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        }
        finally { output.WriteLine(trace.ToString()); }
    }

    private static string Describe(ListView list, ListViewHeaderDragFeedback feedback,
        Point? headerPoint = null)
    {
        IntPtr header = GetHeader(list);
        var hook = GetField<NativeWindow>(feedback, "_header");
        GuiThreadInfo information = ReadGuiThreadInfo(list);
        Point point = headerPoint ?? GetHeaderBounds(list, 2).Location;
        NativeMethods.GetWindowRect(header, out NativeMethods.RECT headerBounds);
        IntPtr hit = WindowFromPoint(new NativeMethods.POINT(
            headerBounds.Left + point.X, headerBounds.Top + point.Y));
        Form? popup = GetOptionalField(feedback, "_dragWindow") as Form;
        IntPtr popupWindow = popup is { IsHandleCreated: true } ? popup.Handle : IntPtr.Zero;
        return $"Main={DescribeWindow(list.FindForm()?.Handle ?? IntPtr.Zero)}; "
            + $"List=0x{list.Handle.ToInt64():X}; Header=0x{header.ToInt64():X}; "
            + $"Hook=0x{hook.Handle.ToInt64():X}; Capture=0x{GetCapture().ToInt64():X}; "
            + $"Hit=0x{hit.ToInt64():X}; GuiCapture=0x{information.Capture.ToInt64():X}; "
            + $"Active={DescribeWindow(information.Active)}; Focus={DescribeWindow(information.Focus)}; "
            + $"Popup={DescribeWindow(popupWindow)}; "
            + $"Style=0x{NativeMethods.GetWindowLong(header, -16):X}; "
            + $"Candidate={(GetOptionalField(feedback, "_candidate") as ColumnHeader)?.Name ?? "none"}; "
            + $"Dragged={feedback.DraggedColumnIndex}; Visible={list.Visible}; "
            + $"PopupVisible={(GetOptionalField(feedback, "_dragWindow") as Form)?.Visible ?? false}; "
            + $"Order={string.Join(",", ColumnReorderNativeInput.GetNativeOrder(list))}";
    }

    private static string DescribeWindow(IntPtr window) => window == IntPtr.Zero ? "none"
        : $"0x{window.ToInt64():X}({Control.FromHandle(window)?.GetType().Name ?? "native"})";

    private static GuiThreadInfo ReadGuiThreadInfo(Control control)
    {
        var information = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        Assert.True(GetGUIThreadInfo(NativeMethods.GetWindowThreadProcessId(control.Handle, out _),
            ref information));
        return information;
    }

    private static void AssertDragDidNotActivatePopup(ListView list,
        ListViewHeaderDragFeedback feedback, GuiThreadInfo pressedState, StringBuilder trace)
    {
        GuiThreadInfo current = ReadGuiThreadInfo(list);
        Form? popup = GetOptionalField(feedback, "_dragWindow") as Form;
        bool popupActive = popup is { IsHandleCreated: true } && current.Active == popup.Handle;
        bool popupFocused = popup is { IsHandleCreated: true } && current.Focus == popup.Handle;
        if (popupActive || popupFocused || current.Active != list.FindForm()!.Handle)
        {
            trace.AppendLine($"Drag changed activation/focus from {DescribeWindow(pressedState.Active)} / "
                + $"{DescribeWindow(pressedState.Focus)}: {Describe(list, feedback)}");
            Assert.Fail(trace.ToString());
        }
    }

    private static IntPtr GetHeader(ListView list) => NativeMethods.SendMessageI(list.Handle,
        NativeMethods.LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);

    private static unsafe Rectangle GetHeaderBounds(ListView list, int logicalColumn)
    {
        NativeMethods.RECT bounds = default;
        Assert.NotEqual(IntPtr.Zero, NativeMethods.SendMessageI(GetHeader(list), 0x1207,
            (IntPtr)logicalColumn, (IntPtr)(&bounds)));
        return Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }

    private static T GetField<T>(object instance, string name) =>
        (T)(GetOptionalField(instance, name)
            ?? throw new InvalidOperationException($"Field '{name}' is null."));

    private static object? GetOptionalField(object instance, string name)
    {
        for (Type? type = instance.GetType(); type is not null; type = type.BaseType)
            if (type.GetField(name, PrivateInstance) is { } field) return field.GetValue(instance);
        throw new MissingFieldException(instance.GetType().FullName, name);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition()) await Task.Delay(30, timeout.Token);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativeMethods.POINT point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo information);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        internal uint Size;
        internal uint Flags;
        internal IntPtr Active;
        internal IntPtr Focus;
        internal IntPtr Capture;
        internal IntPtr MenuOwner;
        internal IntPtr MoveSize;
        internal IntPtr Caret;
        internal NativeMethods.RECT CaretBounds;
    }
}

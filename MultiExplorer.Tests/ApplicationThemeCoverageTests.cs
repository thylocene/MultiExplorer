using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ApplicationThemeCoverageTests
{
    [Theory]
    [InlineData(MessageBoxButtons.OK, "OK")]
    [InlineData(MessageBoxButtons.YesNoCancel, "Yes   No   Cancel")]
    [InlineData(MessageBoxButtons.CancelTryContinue, "Cancel   Try again   Continue")]
    public Task DarkMessageDialogCopiesItsContentWithoutDismissingTheDecision(MessageBoxButtons buttons, string choices) =>
        PanelInitialLoadingTests.RunOnStaAsync(_ =>
        {
            string? copied = null;
            using var dialog = new ThemedMessageDialog("Details of the failure", "Archive creation", buttons,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, text => copied = text);
            MethodInfo processKey = typeof(ThemedMessageDialog).GetMethod("ProcessCmdKey",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!;
            Assert.True((bool)processKey.Invoke(dialog, [new Message(), Keys.Control | Keys.C])!);
            Assert.NotNull(copied);
            Assert.Contains("Archive creation", copied);
            Assert.Contains("Details of the failure", copied);
            Assert.Contains(choices, copied);
            Assert.Equal(DialogResult.None, dialog.DialogResult);
            return Task.CompletedTask;
        });

    [Fact]
    public async Task DarkMarqueeStartsAndStopsWhenItsSpeedChangesThroughTheNativeControl()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var progress = new ThemedProgressBar
                {
                    Size = new(240, 24), Style = ProgressBarStyle.Marquee,
                    MarqueeAnimationSpeed = 0, Visible = false,
                };
                owner.Controls.Add(progress);
                ThemeManager.ApplyTo(owner);
                progress.Visible = true;
                ProgressBar native = progress;
                native.MarqueeAnimationSpeed = 30;
                var animation = (System.Windows.Forms.Timer)typeof(ThemedProgressBar)
                    .GetField("_animation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(progress)!;
                Assert.True(animation.Enabled);
                int ticks = 0;
                animation.Tick += (_, _) => ticks++;
                int[] Capture()
                {
                    using var bitmap = new Bitmap(progress.Width, progress.Height);
                    progress.DrawToBitmap(bitmap, progress.ClientRectangle);
                    return Enumerable.Range(0, bitmap.Width)
                        .Select(x => bitmap.GetPixel(x, bitmap.Height / 2).ToArgb()).ToArray();
                }
                int[] before = Capture();
                await Task.Delay(150);
                Assert.True(ticks > 0);
                Assert.False(before.SequenceEqual(Capture()));
                native.MarqueeAnimationSpeed = 0;
                Assert.False(animation.Enabled);
                native.MarqueeAnimationSpeed = 30;
                Assert.True(animation.Enabled);
                ThemeManager.SetCurrent(ApplicationTheme.Light);
                progress.ApplyTheme();
                Assert.False(animation.Enabled);
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                progress.ApplyTheme();
                Assert.True(animation.Enabled);
                progress.Visible = false;
                Assert.False(animation.Enabled);
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Theory]
    [InlineData(1F)]
    [InlineData(1.5F)]
    [InlineData(2F)]
    [InlineData(2.5F)]
    public async Task CompactBusyArchiveDialogThemesItsPanelScrollbarOnScreen(float scale)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.ArchiveScrollTheme.");
        string source = Path.Combine(root.FullName, "example.txt");
        await File.WriteAllTextAsync(source, "Scrollbar theme fixture");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                Application.EnableVisualStyles();
                ApplicationTheme previous = ThemeManager.Current;
                try
                {
                    ThemeManager.SetCurrent(ApplicationTheme.Dark);
                    var writer = new WaitingArchiveWriter();
                    using var dialog = new ArchiveCreateDialog([source], writer);
                    dialog.StartPosition = FormStartPosition.Manual;
                    dialog.Location = new(-30000, -30000);
                    dialog.Show(owner);
                    var create = (RoundedButton)dialog.Controls.Find("btnCreate", true).Single();
                    var cancel = (RoundedButton)dialog.Controls.Find("btnCancel", true).Single();
                    var panel = (Panel)dialog.Controls.Find("pnlScroll", true).Single();
                    var destination = (TextBox)dialog.Controls.Find("txtDestination", true).Single();
                    await WaitUntilAsync(() => create.Enabled && destination.TextLength > 0);
                    dialog.Scale(new SizeF(scale, scale));
                    Rectangle workArea = Screen.FromControl(owner).WorkingArea;
                    dialog.ClientSize = new(Math.Min((int)(660 * scale), workArea.Width - 80),
                        Math.Min((int)(335 * scale), workArea.Height - 100));
                    create.PerformClick();
                    await WaitUntilAsync(() => writer.Started && HasBar(panel, horizontal: false));
                    dialog.Location = new(workArea.Left + 24, workArea.Top + 24);
                    dialog.TopMost = true;
                    dialog.Refresh();
                    await Task.Delay(150);

                    var info = new ScrollBarInfo { Size = (uint)Marshal.SizeOf<ScrollBarInfo>() };
                    Assert.True(GetScrollBarInfo(panel.Handle, -5, ref info));
                    Control surface = Assert.Single(NativeSurfaces(dialog).Where(control => control.Visible
                        && control.Name == "textVerticalScrollTheme"));
                    Assert.True(NativeMethods.GetWindowRect(surface.Handle, out NativeMethods.RECT bounds));
                    Assert.Equal(info.Bounds.Top, bounds.Top);
                    Assert.Equal(info.Bounds.Bottom, bounds.Bottom);
                    Assert.Equal((IntPtr)(-1), NativeMethods.SendMessageI(surface.Handle, 0x0084, IntPtr.Zero, IntPtr.Zero));
                    Assert.False(surface.TabStop);
                    var slider = (TrackBar)dialog.Controls.Find("trkLevel", true).Single();
                    var channel = new NativeMethods.RECT();
                    SendMessageTrackRectangle(slider.Handle, 0x041A /* TBM_GETCHANNELRECT */, IntPtr.Zero, ref channel);
                    using (var image = new Bitmap(slider.Width, slider.Height))
                    {
                        slider.DrawToBitmap(image, slider.ClientRectangle);
                        Assert.Equal(ThemeManager.Border.ToArgb(),
                            image.GetPixel(channel.Left + 2, (channel.Top + channel.Bottom) / 2).ToArgb());
                    }
                    using (var pixel = new Bitmap(1, 1))
                    {
                        using (Graphics graphics = Graphics.FromImage(pixel))
                            graphics.CopyFromScreen(info.Bounds.Left + 1, info.Bounds.Top + 1, 0, 0, new Size(1, 1));
                        Assert.Equal(ThemeManager.Surface.ToArgb(), pixel.GetPixel(0, 0).ToArgb());
                    }

                    if (Environment.GetEnvironmentVariable("MULTIEXPLORER_THEME_REVIEW_CAPTURE") is { Length: > 0 } directory)
                    {
                        Directory.CreateDirectory(directory);
                        Assert.True(NativeMethods.GetWindowRect(dialog.Handle, out NativeMethods.RECT window));
                        using var image = new Bitmap(window.Right - window.Left, window.Bottom - window.Top);
                        using (Graphics graphics = Graphics.FromImage(image))
                            graphics.CopyFromScreen(window.Left, window.Top, 0, 0, image.Size);
                        image.Save(Path.Combine(directory, $"archive-compact-busy-{(int)(scale * 100)}.png"));
                    }

                    NativeMethods.SendMessageI(panel.Handle, 0x0115, (IntPtr)3, IntPtr.Zero); // SB_PAGEDOWN
                    Assert.True(panel.AutoScrollPosition.Y < 0);
                    ThemeManager.SetCurrent(ApplicationTheme.Light);
                    ThemeManager.ApplyTo(dialog);
                    Assert.False(surface.Visible);
                    ThemeManager.SetCurrent(ApplicationTheme.Dark);
                    ThemeManager.ApplyTo(dialog);
                    Assert.True(surface.Visible);
                    Assert.True(owner.Enabled);
                    cancel.PerformClick();
                    await WaitUntilAsync(() => dialog.IsDisposed);
                    Assert.True(surface.IsDisposed);
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class WaitingArchiveWriter : IArchiveCreationService
    {
        internal bool Started { get; private set; }

        public async Task<OperationErrorAggregator?> CreateAsync(IReadOnlyList<string> sources, string destination,
            ArchiveCreationOptions options, bool overwrite, IProgress<ArchiveCreationProgress>? progress,
            CancellationToken cancellationToken)
        {
            Started = true;
            progress?.Report(new("Compressing: example.txt"));
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        }
    }

    [Theory]
    [InlineData(1F)]
    [InlineData(1.5F)]
    [InlineData(2F)]
    [InlineData(2.5F)]
    public async Task DialogCatalogueRendersTheApplicationSurfacesAtSupportedScales(float scale)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.DialogThemeCatalogue.");
        try
        {
            string file = Path.Combine(root.FullName, "example.txt");
            await File.WriteAllTextAsync(file, "Theme review fixture");
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                try
                {
                    ThemeManager.SetCurrent(ApplicationTheme.Dark);
                    (string Name, Func<Form> Create)[] dialogs =
                    [
                        ("settings", () => new SettingsForm(new(ApplicationTheme.Dark, 4, 69, false, false, false, true, false, false, false), () => { })),
                        ("search", () => new FileSearchDialog(root.FullName, new AppSettings(), new FileSearchService(), () => { }, (_, _, _, _) => { })),
                        ("date-picker", () => new SearchDateTimeDialog("Modified", new(DateTime.Today))),
                        ("hotkey", () => new HotkeyDialog(4, 69)),
                        ("archive-create", () => new ArchiveCreateDialog([file], new ArchiveCreationService())),
                        ("archive-extract", () => new ArchiveExtractDialog(root.FullName)),
                        ("archive-password", () => new ArchivePasswordDialog(Path.Combine(root.FullName, "example.zip"), false)),
                        ("shortcuts", () => new KeyboardShortcutsForm(new AppSettings())),
                        ("delete-confirmation", () => new DeleteConfirmationDialog(FileOperationKind.Delete, [file])),
                        ("operation-exit", () => new OperationExitDialog(1, "Copying example.txt")),
                        ("share", () => new ShareDialog([file], new FileSharingService(), (_, _) => { }, (_, _) => false)),
                    ];
                    foreach ((string name, Func<Form> create) in dialogs)
                    {
                        using Form dialog = create();
                        dialog.Scale(new SizeF(scale, scale));
                        dialog.Show(owner);
                        dialog.PerformLayout();
                        await Task.Delay(20);
                        Assert.True(dialog.BackColor.GetBrightness() < .4F, name + " has a light form surface.");
                        Capture(dialog, $"catalogue-{name}-{scale}");
                        if (dialog is SettingsForm settings)
                        {
                            var tabs = (TabControl)settings.Controls.Find("tabSettings", true).Single();
                            foreach (TabPage page in tabs.TabPages)
                            {
                                tabs.SelectedTab = page;
                                settings.PerformLayout();
                                Capture(settings, $"catalogue-settings-{page.Name}-{scale}");
                            }
                        }
                        dialog.Close();
                    }
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(1F)]
    [InlineData(1.5F)]
    [InlineData(2F)]
    [InlineData(2.5F)]
    public async Task SummaryScrollbarsFollowContentAndStayThemedAcrossResizeAndThemeChanges(float scale)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.SummaryTheme.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                try
                {
                    ThemeManager.SetCurrent(ApplicationTheme.Dark);
                    using var dialog = new FileSearchDialog(root.FullName, new AppSettings(), new FileSearchService(),
                        () => { }, (_, _, _, _) => { });
                    var messages = Assert.IsType<RichTextBox>(dialog.Controls.Find("searchMessages", true).Single());
                    owner.Controls.Add(messages);
                    owner.ClientSize = new((int)(600 * scale), (int)(240 * scale));
                    ThemeManager.ApplyTo(owner);
                    string longLine = new('W', 1000);
                    (string Text, bool Horizontal, bool Vertical)[] cases =
                    [
                        ("Ready.", false, false), (longLine, true, false),
                        (string.Join('\n', Enumerable.Repeat("Short line", 300)), false, true),
                        (string.Join('\n', Enumerable.Repeat(longLine, 300)), true, true),
                        ("Ready.", false, false),
                    ];
                    foreach ((string text, bool horizontal, bool vertical) in cases)
                    {
                        messages.Text = text;
                        await WaitUntilAsync(() => HasBar(messages, horizontal: true) == horizontal
                            && HasBar(messages, horizontal: false) == vertical);
                        messages.Refresh();
                        Control[] surfaces = NativeSurfaces(owner).Where(control => control.Visible).ToArray();
                        Assert.Equal((horizontal ? 1 : 0) + (vertical ? 1 : 0) + (horizontal && vertical ? 1 : 0), surfaces.Length);
                        foreach (Control surface in surfaces)
                        {
                            Assert.Equal((IntPtr)(-1), NativeMethods.SendMessageI(surface.Handle, 0x0084, IntPtr.Zero, IntPtr.Zero));
                            Assert.False(surface.TabStop);
                            Assert.True(NativeMethods.GetWindowRect(surface.Handle, out NativeMethods.RECT actual));
                            if (surface.Name != "textScrollCornerTheme")
                            {
                                var info = new ScrollBarInfo { Size = (uint)Marshal.SizeOf<ScrollBarInfo>() };
                                Assert.True(GetScrollBarInfo(messages.Handle, surface.Name == "textHorizontalScrollTheme" ? -6 : -5, ref info));
                                Assert.Equal(info.Bounds.Left, actual.Left);
                                Assert.Equal(info.Bounds.Top, actual.Top);
                                Assert.Equal(info.Bounds.Right, actual.Right);
                                Assert.Equal(info.Bounds.Bottom, actual.Bottom);
                            }
                            using var image = new Bitmap(surface.Width, surface.Height);
                            surface.DrawToBitmap(image, surface.ClientRectangle);
                            Assert.Equal(ThemeManager.Surface.ToArgb(), image.GetPixel(0, 0).ToArgb());
                        }
                        Assert.Equal(text, messages.Text);
                        Capture(owner, $"summary-{scale}-{horizontal}-{vertical}");
                    }
                    messages.Text = string.Join('\n', Enumerable.Repeat(longLine, 300));
                    await WaitUntilAsync(() => HasBar(messages, true) && HasBar(messages, false));
                    NativeMethods.SendMessageI(messages.Handle, 0x0115, (IntPtr)7, IntPtr.Zero);
                    Assert.True(messages.GetCharIndexFromPosition(new(2, 2)) > 0);
                    ThemeManager.SetCurrent(ApplicationTheme.Light);
                    ThemeManager.ApplyTo(owner);
                    Assert.DoesNotContain(NativeSurfaces(owner), surface => surface.Visible);
                    ThemeManager.SetCurrent(ApplicationTheme.Dark);
                    ThemeManager.ApplyTo(owner);
                    messages.Refresh();
                    Assert.Equal(3, NativeSurfaces(owner).Count(surface => surface.Visible));
                    messages.Clear();
                    owner.ClientSize = new(900, 450);
                    await WaitUntilAsync(() => !HasBar(messages, true) && !HasBar(messages, false));
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task LateCreatedGridsAndEditorsReceiveTheSharedThemeWithoutManualDialogHooks()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                ThemeManager.ApplyTo(owner);
                using var grid = new DataGridView
                {
                    Size = new(320, 180), AllowUserToAddRows = false, AutoGenerateColumns = false,
                    DataSource = new BindingList<ThemeRow>(Enumerable.Range(0, 50).Select(index => new ThemeRow(new string('x', 100))).ToList()),
                };
                grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(ThemeRow.Text), Width = 1200 });
                owner.Controls.Add(grid);
                grid.PerformLayout();
                Assert.Equal(ThemeManager.Window, grid.BackgroundColor);
                Assert.Equal(ThemeManager.Text, grid.DefaultCellStyle.ForeColor);
                Assert.False(grid.EnableHeadersVisualStyles);
                grid.Refresh();
                Assert.Equal(2, grid.Controls.Cast<Control>().Count(control => control.Name == "comparisonScrollBarTheme" && control.Visible));
                using var combo = new ComboBox { Top = 200, Width = 250, DropDownStyle = ComboBoxStyle.DropDownList };
                combo.Items.AddRange(["First", "Second"]);
                owner.Controls.Add(combo);
                Assert.Equal(ThemeManager.Window, combo.BackColor);
                Assert.Equal(DrawMode.OwnerDrawFixed, combo.DrawMode);
                combo.SelectedIndex = 1;
                Assert.Equal("Second", combo.Text);
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RadioButtonsProgressAndTooltipsUseDarkSurfacesWithoutChangingTheirValues(bool disabled)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var radio = new RadioButton { Text = "Built-in viewer", Checked = true, Size = new(250, 35), Enabled = !disabled };
                using var progress = new ThemedProgressBar { Top = 50, Size = new(250, 25), Value = 50, Enabled = !disabled };
                using var numeric = new NumericUpDown { Top = 90, Size = new(150, 30), Maximum = 9998, Value = 2026, Enabled = !disabled };
                owner.Controls.AddRange([radio, progress, numeric]);
                ThemeManager.ApplyTo(owner);
                foreach (Control control in new Control[] { radio, progress })
                {
                    using var image = new Bitmap(control.Width, control.Height);
                    control.DrawToBitmap(image, control.ClientRectangle);
                    Assert.True(image.GetPixel(control.Width - 3, 3).GetBrightness() < .4F);
                }
                Assert.True(radio.Checked);
                Assert.Equal(50, progress.Value);
                Assert.Equal(2026, numeric.Value);
                Capture(owner, "shared-controls-" + disabled);
                using var tip = new ThemedToolTip();
                using var bitmap = new Bitmap(250, 40);
                using Graphics graphics = Graphics.FromImage(bitmap);
                var args = new DrawToolTipEventArgs(graphics, owner, radio, new(0, 0, 250, 40),
                    "Tooltip text", owner.BackColor, owner.ForeColor, owner.Font);
                typeof(ToolTip).GetMethod("OnDraw", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tip, [args]);
                Assert.Equal(ThemeManager.Surface.ToArgb(), bitmap.GetPixel(3, 3).ToArgb());
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    private sealed record ThemeRow(string Text);

    [Fact]
    public async Task VisibleNativeTextScrollbarsUseTheDarkTrackOnScreen()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            Point location = owner.Location;
            bool topMost = owner.TopMost;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var text = new RichTextBox
                {
                    Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false,
                    ScrollBars = RichTextBoxScrollBars.Both,
                    Text = string.Join('\n', Enumerable.Repeat(new string('W', 1000), 200)),
                };
                owner.Controls.Add(text);
                owner.ClientSize = new(640, 320);
                ThemeManager.ApplyTo(owner);
                Rectangle workArea = Screen.FromControl(owner).WorkingArea;
                owner.Location = new(workArea.Left + 24, workArea.Top + 24);
                owner.TopMost = true;
                owner.Refresh();
                await Task.Delay(150);
                foreach (int objectId in new[] { -5, -6 })
                {
                    var info = new ScrollBarInfo { Size = (uint)Marshal.SizeOf<ScrollBarInfo>() };
                    Assert.True(GetScrollBarInfo(text.Handle, objectId, ref info));
                    using var pixel = new Bitmap(1, 1);
                    using (Graphics graphics = Graphics.FromImage(pixel))
                        graphics.CopyFromScreen(info.Bounds.Left + 1, info.Bounds.Top + 1, 0, 0, new Size(1, 1));
                    Assert.Equal(ThemeManager.Surface.ToArgb(), pixel.GetPixel(0, 0).ToArgb());
                }
                if (Environment.GetEnvironmentVariable("MULTIEXPLORER_THEME_REVIEW_CAPTURE") is { Length: > 0 } directory)
                {
                    Directory.CreateDirectory(directory);
                    Assert.True(NativeMethods.GetWindowRect(owner.Handle, out NativeMethods.RECT bounds));
                    using var image = new Bitmap(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
                    using (Graphics graphics = Graphics.FromImage(image))
                        graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, image.Size);
                    image.Save(Path.Combine(directory, "native-text-scrollbars-onscreen.png"));
                }
            }
            finally
            {
                owner.TopMost = topMost;
                owner.Location = location;
                ThemeManager.SetCurrent(previous);
            }
        });
    }

    [Theory]
    [InlineData(MessageBoxButtons.OK, MessageBoxDefaultButton.Button1, DialogResult.OK, 1F)]
    [InlineData(MessageBoxButtons.OKCancel, MessageBoxDefaultButton.Button2, DialogResult.Cancel, 1.5F)]
    [InlineData(MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2, DialogResult.No, 2F)]
    [InlineData(MessageBoxButtons.YesNoCancel, MessageBoxDefaultButton.Button3, DialogResult.Cancel, 2.5F)]
    [InlineData(MessageBoxButtons.RetryCancel, MessageBoxDefaultButton.Button1, DialogResult.Retry, 1F)]
    [InlineData(MessageBoxButtons.AbortRetryIgnore, MessageBoxDefaultButton.Button3, DialogResult.Ignore, 1F)]
    [InlineData(MessageBoxButtons.CancelTryContinue, MessageBoxDefaultButton.Button2, DialogResult.TryAgain, 1F)]
    public async Task DarkPromptsPreserveTheirChoicesAndDefaultAction(MessageBoxButtons buttons,
        MessageBoxDefaultButton defaultButton, DialogResult expected, float scale)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var dialog = new ThemedMessageDialog("Confirm the requested action.\n" + new string('x', 2000),
                    "Theme review", buttons, MessageBoxIcon.Warning, defaultButton);
                dialog.Scale(new SizeF(scale, scale));
                dialog.Show(owner);
                RoundedButton accept = Assert.IsType<RoundedButton>(dialog.AcceptButton);
                Assert.Equal(expected, accept.DialogResult);
                Assert.Equal(ThemeManager.Background, dialog.BackColor);
                foreach (RoundedButton button in dialog.Controls.Find("flpButtons", true).Single().Controls)
                {
                    Assert.True(button.Parent!.ClientRectangle.Contains(button.Bounds));
                    Assert.True(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width);
                }
                var text = (RichTextBox)dialog.Controls.Find("txtMessage", true).Single();
                Assert.True(text.ReadOnly);
                Assert.True(text.BackColor.GetBrightness() < .4F);
                Capture(dialog, $"prompt-{buttons}-{scale}");
                accept.PerformClick();
                Assert.Equal(expected, dialog.DialogResult);
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    private static bool HasBar(Control control, bool horizontal) =>
        (GetWindowLongPtr(control.Handle, -16).ToInt64() & (horizontal ? 0x00100000 : 0x00200000)) != 0;

    private static List<Control> NativeSurfaces(Control root)
    {
        var controls = new List<Control>();
        NativeMethods.EnumChildWindows(root.Handle, (window, _) =>
        {
            if (Control.FromHandle(window) is { } control && control.Name.StartsWith("text", StringComparison.Ordinal)
                && control.Name.EndsWith("Theme", StringComparison.Ordinal)) controls.Add(control);
            return true;
        }, IntPtr.Zero);
        return controls;
    }

    private static void Capture(Control control, string name)
    {
        if (Environment.GetEnvironmentVariable("MULTIEXPLORER_THEME_REVIEW_CAPTURE") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        using var image = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
        image.Save(Path.Combine(directory, name + ".png"));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScrollBarInfo
    {
        internal uint Size;
        internal NativeMethods.RECT Bounds;
        internal int LineButton, ThumbTop, ThumbBottom, Reserved;
        internal uint State, TopArrow, TopPage, Thumb, BottomPage, BottomArrow;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetScrollBarInfo(IntPtr window, int objectId, ref ScrollBarInfo info);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageTrackRectangle(IntPtr window, int message, IntPtr wParam, ref NativeMethods.RECT rectangle);
}

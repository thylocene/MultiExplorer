namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class SettingsFormTests
{
    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.5f, false)]
    [InlineData(2f, false)]
    [InlineData(2.5f, false)]
    [InlineData(1f, true)]
    [InlineData(1.5f, true)]
    [InlineData(2f, true)]
    [InlineData(2.5f, true)]
    public void SettingsTabs_RemainReadableAtSupportedScales(float scale, bool dark)
    {
        RunOnSta(() =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                int explorerRequests = 0;
                using var form = new SettingsForm(new SettingsDialogState(ThemeManager.Current,
                    0, 0, true, true, false, true, false, false, false, 100),
                    () => explorerRequests++);
                using var scaledFont = new Font(form.Font.FontFamily, form.Font.Size * scale);
                form.Font = scaledFont;
                form.Scale(new SizeF(scale, scale));
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-30000, -30000);
                form.Show();
                form.FitHeightToContent();
                var tabs = (TabControl)form.Controls.Find("tabSettings", true).Single();
                Assert.Equal(new[] { "Explorer Options", "Performance", "Appearance", "Hotkey",
                    "Startup and window behaviour", "Integration" },
                    tabs.TabPages.Cast<TabPage>().Select(page => page.Text));
                Size dialogSize = form.ClientSize;
                for (int index = 0; index < tabs.TabCount; index++)
                {
                    tabs.SelectedIndex = index;
                    form.PerformLayout();
                    string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_SETTINGS_CAPTURE");
                    if (!string.IsNullOrWhiteSpace(captures) && scale is 1f or 2.5f)
                    {
                        Directory.CreateDirectory(captures);
                        using var bitmap = new Bitmap(form.Width, form.Height);
                        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                        bitmap.Save(Path.Combine(captures, $"settings-{dark}-{scale}-{index}.png"));
                    }
                    TabPage page = tabs.TabPages[index];
                    Assert.True(page.Visible, page.Name + " is hidden.");
                    Assert.Equal(dialogSize, form.ClientSize);
                    AssertFullyVisible(form, page);
                    foreach (Control option in page.Controls[0].Controls)
                    {
                        AssertFullyVisible(form, option);
                        Assert.True(page.ClientRectangle.Contains(
                            page.RectangleToClient(option.RectangleToScreen(option.ClientRectangle))),
                            option.Name + " extends beyond its tab.");
                        if (option is CheckBox or RadioButton or Label)
                            Assert.True(option.Height >= option.GetPreferredSize(
                                new Size(option.Width, 0)).Height, option.Name + " clips its text.");
                    }
                    for (int header = 0; header < tabs.TabCount; header++)
                    {
                        Rectangle bounds = tabs.GetTabRect(header);
                        Assert.True(tabs.ClientRectangle.Contains(bounds), tabs.TabPages[header].Text);
                        int textWidth = TextRenderer.MeasureText(tabs.TabPages[header].Text,
                            tabs.Font, Size.Empty, TextFormatFlags.NoPadding).Width;
                        Assert.True(bounds.Width >= textWidth,
                            $"{tabs.TabPages[header].Text}: tab width {bounds.Width}, text width {textWidth}.");
                    }
                    foreach (string name in new[] { "btnSave", "btnCancel" })
                    {
                        var button = (RoundedButton)form.Controls.Find(name, true).Single();
                        Assert.True(button.Visible, button.Name + " is hidden.");
                        AssertFullyVisible(form, button);
                        Assert.True(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width);
                    }
                    if (page.Name == "tabIntegration")
                    {
                        var openLog = (RoundedButton)form.Controls.Find("btnOpenLog", true).Single();
                        var clearLog = (RoundedButton)form.Controls.Find("btnClearLog", true).Single();
                        foreach (RoundedButton button in new[] { openLog, clearLog })
                        {
                            Assert.True(button.Visible);
                            AssertFullyVisible(form, button);
                            Assert.True(button.Parent!.ClientRectangle.Contains(button.Bounds),
                                button.Name + " extends beyond the log actions.");
                            Assert.True(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width);
                        }
                        Assert.False(openLog.Bounds.IntersectsWith(clearLog.Bounds));
                    }
                }
                tabs.SelectedIndex = 0;
                ((RoundedButton)form.Controls.Find("btnOpenExplorerOptions", true).Single()).PerformClick();
                Assert.Equal(1, explorerRequests);
                Assert.Equal(100, form.MaximumTabsPerPane);
                Assert.False(form.UseFastLocalMove);
                Assert.True(form.SmoothScrollingEnabled);
                ((CheckBox)form.Controls.Find("chkSmoothScrolling", true).Single()).Checked = false;
                Assert.False(form.SmoothScrollingEnabled);
                ((CheckBox)form.Controls.Find("chkFastLocalMove", true).Single()).Checked = true;
                Assert.True(form.UseFastLocalMove);
                Assert.True(form.UseFastLocalCopy);
                ((CheckBox)form.Controls.Find("chkFastLocalCopy", true).Single()).Checked = false;
                Assert.False(form.UseFastLocalCopy);
                var maximum = (NumericUpDown)form.Controls.Find("nudMaximumTabsPerPane", true).Single();
                maximum.Value = 1;
                Assert.Equal(1, form.MaximumTabsPerPane);
                maximum.Value = 100;
                Assert.Equal(100, form.MaximumTabsPerPane);
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Fact]
    public void DismissButton_TracksUnsavedValuesAndReturnsToCloseWhenTheyAreRestored()
    {
        RunOnSta(() =>
        {
            using var form = new SettingsForm(new SettingsDialogState(ApplicationTheme.Light,
                0, 0, true, false, false, true, false, false, false,
                ShowStartupNotification: false), () => { });
            var dismiss = (RoundedButton)form.Controls.Find("btnCancel", true).Single();
            Assert.Equal("Close", dismiss.Text);
            Assert.Equal(DialogResult.Cancel, dismiss.DialogResult);
            foreach (string name in new[]
            {
                "chkConfirmDeletions", "chkOpenDroppedTabs", "chkSortFoldersWithFiles",
                "chkBrowseArchives", "chkArchiveAppendDateTime", "chkFastLocalCopy",
                "chkFastCompressedDestinations", "chkFastLocalMove", "chkDirect3DRendering",
                "chkSmoothScrolling", "chkStartWithWindows", "chkShowStartupNotification",
                "chkMinimizeToTray", "chkMultipleViewerWindows",
            })
            {
                var option = (CheckBox)form.Controls.Find(name, true).Single();
                bool initial = option.Checked;
                option.Checked = !initial;
                Assert.Equal("Cancel", dismiss.Text);
                option.Checked = initial;
                Assert.Equal("Close", dismiss.Text);
            }

            var theme = (ComboBox)form.Controls.Find("cmbTheme", true).Single();
            theme.SelectedIndex = 1;
            Assert.Equal("Cancel", dismiss.Text);
            var tabs = (NumericUpDown)form.Controls.Find("nudMaximumTabsPerPane", true).Single();
            decimal original = tabs.Value;
            tabs.Value++;
            theme.SelectedIndex = 0;
            Assert.Equal("Cancel", dismiss.Text);
            tabs.Value = original;
            Assert.Equal("Close", dismiss.Text);

            foreach (string name in new[] { "rdoBuiltInViewer", "rdoQuickLook" })
            {
                ((RadioButton)form.Controls.Find(name, true).Single()).Checked = true;
                Assert.Equal("Cancel", dismiss.Text);
                ((RadioButton)form.Controls.Find("rdoViewerDisabled", true).Single()).Checked = true;
                Assert.Equal("Close", dismiss.Text);
            }
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CompressedCopySwitchPreservesChoiceWhenMasterIsDisabled(bool fastCopy, bool compressedCopy)
    {
        RunOnSta(() =>
        {
            var state = new SettingsDialogState(ApplicationTheme.Light, 0, 0, false, false, false,
                true, false, false, false, UseFastLocalCopy: fastCopy,
                UseFastCopyForCompressedDestinations: compressedCopy);
            using var form = new SettingsForm(state, () => { });
            var tabs = (TabControl)form.Controls.Find("tabSettings", true).Single();
            var performance = (TabPage)form.Controls.Find("tabPerformance", true).Single();
            tabs.SelectedTab = performance;
            var master = (CheckBox)form.Controls.Find("chkFastLocalCopy", true).Single();
            var option = (CheckBox)form.Controls.Find("chkFastCompressedDestinations", true).Single();
            Assert.Same(performance, option.Parent!.Parent);
            Assert.Equal(fastCopy, option.Enabled);
            Assert.Equal(compressedCopy, option.Checked);
            Assert.Equal(compressedCopy, form.UseFastCopyForCompressedDestinations);
            master.Checked = false;
            Assert.False(option.Enabled);
            Assert.Equal(compressedCopy, option.Checked);
            master.Checked = true;
            Assert.True(option.Enabled);
            Assert.Equal(compressedCopy, option.Checked);
            option.Checked = !compressedCopy;
            Assert.Equal(!compressedCopy, form.UseFastCopyForCompressedDestinations);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void StartupNotification_RequiresAutomaticStartup(bool automaticStartup, bool notification)
    {
        RunOnSta(() =>
        {
            using var form = new SettingsForm(new SettingsDialogState(ApplicationTheme.Light,
                0, 0, automaticStartup, true, false, true, false, false, false,
                ShowStartupNotification: notification), () => { });
            var automatic = (CheckBox)form.Controls.Find("chkStartWithWindows", true).Single();
            var greeting = (CheckBox)form.Controls.Find("chkShowStartupNotification", true).Single();
            Assert.Equal(automaticStartup, greeting.Enabled);
            Assert.Equal(automaticStartup && notification, greeting.Checked);
            Assert.Equal(automaticStartup && notification, form.ShowStartupNotification);
            automatic.Checked = true;
            Assert.True(greeting.Enabled);
            greeting.Checked = true;
            Assert.True(form.ShowStartupNotification);
            automatic.Checked = false;
            Assert.False(greeting.Enabled);
            Assert.False(greeting.Checked);
            Assert.False(form.ShowStartupNotification);
            automatic.Checked = true;
            Assert.True(greeting.Enabled);
            Assert.False(greeting.Checked);
            Assert.False(form.ShowStartupNotification);
        });
    }

    [Fact]
    public void SettingsForm_IsDpiAwareAndPreservesValuesAcrossTabs()
    {
        RunOnSta(() =>
        {
            var state = new SettingsDialogState(ApplicationTheme.Dark,
                NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT, 0x4B,
                StartWithWindows: true, MinimizeToTray: false, QuickLookEnabled: true,
                ConfirmFileAndFolderDeletions: false, OpenExplorerWhenTabDroppedOutside: true,
                SortFoldersWithFilesByName: true, UseDirect3DRendering: true,
                MaximumTabsPerPane: 75, BrowseArchivesAsFolders: true, ShowStartupNotification: false,
                UseFastLocalMove: true, ArchiveAppendDateTime: false);
            using var form = new SettingsForm(state, () => { });
            var tabs = (TabControl)form.Controls.Find("tabSettings", true).Single();
            foreach (TabPage page in tabs.TabPages) tabs.SelectedTab = page;
            Assert.Equal(AutoScaleMode.Dpi, form.AutoScaleMode);
            Assert.Equal(new SizeF(form.DeviceDpi, form.DeviceDpi), form.AutoScaleDimensions);
            Assert.Equal(ApplicationTheme.Dark, form.SelectedTheme);
            Assert.Equal(state.HotkeyModifiers, form.SelectedHotkeyModifiers);
            Assert.Equal(state.HotkeyVirtualKey, form.SelectedHotkeyVirtualKey);
            Assert.True(form.StartWithWindows);
            Assert.False(form.ShowStartupNotification);
            Assert.False(form.MinimizeToTray);
            Assert.True(form.QuickLookEnabled);
            Assert.False(form.ConfirmFileAndFolderDeletions);
            Assert.True(form.OpenExplorerWhenTabDroppedOutside);
            Assert.True(form.SortFoldersWithFilesByName);
            Assert.True(form.UseDirect3DRendering);
            Assert.True(form.BrowseArchivesAsFolders);
            Assert.False(form.ArchiveAppendDateTime);
            var archiveDateTime = (CheckBox)form.Controls.Find("chkArchiveAppendDateTime", true).Single();
            archiveDateTime.Checked = true;
            Assert.True(form.ArchiveAppendDateTime);
            Assert.True(form.UseFastLocalMove);
            Assert.Equal(75, form.MaximumTabsPerPane);
            Assert.Same(form.Controls.Find("btnSave", true).Single(), form.AcceptButton);
            Assert.Same(form.Controls.Find("btnCancel", true).Single(), form.CancelButton);
        });
    }

    [Theory]
    [InlineData(ApplicationTheme.Light)]
    [InlineData(ApplicationTheme.Dark)]
    public void ThemeDropdown_HoverRowUsesReadableThemeColors(ApplicationTheme theme)
    {
        RunOnSta(() =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(theme);
                using var form = new SettingsForm(new SettingsDialogState(theme,
                    0, 0, false, false, false, true, false, false, false), () => { });
                var combo = (ComboBox)form.Controls.Find("cmbTheme", true).Single();
                Assert.Equal(DrawMode.OwnerDrawFixed, combo.DrawMode);
                using var bitmap = new Bitmap(180, 30);
                using Graphics graphics = Graphics.FromImage(bitmap);
                var args = new DrawItemEventArgs(graphics, combo.Font,
                    new Rectangle(0, 0, bitmap.Width, bitmap.Height), 0,
                    DrawItemState.Selected);
                typeof(ComboBox).GetMethod("OnDrawItem",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!.Invoke(combo, [args]);

                Assert.Equal(ThemeManager.MenuHighlight.ToArgb(), bitmap.GetPixel(1, 1).ToArgb());
                Assert.Contains(ThemeManager.MenuHighlightText.ToArgb(),
                    Enumerable.Range(4, 80).SelectMany(x => Enumerable.Range(0, bitmap.Height)
                        .Select(y => bitmap.GetPixel(x, y).ToArgb())));
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Theory]
    [InlineData(ApplicationTheme.Light, 1f)]
    [InlineData(ApplicationTheme.Light, 1.5f)]
    [InlineData(ApplicationTheme.Light, 2f)]
    [InlineData(ApplicationTheme.Light, 2.5f)]
    [InlineData(ApplicationTheme.Dark, 1f)]
    [InlineData(ApplicationTheme.Dark, 1.5f)]
    [InlineData(ApplicationTheme.Dark, 2f)]
    [InlineData(ApplicationTheme.Dark, 2.5f)]
    public void ThemeDropdown_FocusCueUsesThePaintedBackground(ApplicationTheme theme, float scale)
    {
        RunOnSta(() =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(theme);
                using var form = new SettingsForm(new SettingsDialogState(theme,
                    0, 0, false, false, false, true, false, false, false), () => { });
                var combo = (ComboBox)form.Controls.Find("cmbTheme", true).Single();
                combo.SelectedIndex = 1;
                using var font = new Font(combo.Font.FontFamily, combo.Font.SizeInPoints * scale);
                var bounds = new Rectangle(0, 0, (int)(180 * scale), (int)(30 * scale));
                using var unfocused = new Bitmap(bounds.Width, bounds.Height);
                using var focused = new Bitmap(bounds.Width, bounds.Height);
                void Render(Bitmap bitmap, bool focus)
                {
                    using Graphics graphics = Graphics.FromImage(bitmap);
                    DrawItemState state = DrawItemState.Selected | DrawItemState.ComboBoxEdit;
                    if (focus) state |= DrawItemState.Focus;
                    var args = new DrawItemEventArgs(graphics, font, bounds, 1, state,
                        Color.White, Color.FromArgb(0, 120, 215));
                    typeof(ComboBox).GetMethod("OnDrawItem",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(combo, [args]);
                }
                Render(unfocused, false);
                Render(focused, true);
                Point[] border = Enumerable.Range(0, bounds.Width)
                    .SelectMany(x => new[] { new Point(x, 0), new Point(x, bounds.Height - 1) })
                    .Concat(Enumerable.Range(1, bounds.Height - 2)
                        .SelectMany(y => new[] { new Point(0, y), new Point(bounds.Width - 1, y) }))
                    .ToArray();
                Assert.Contains(border, point => focused.GetPixel(point.X, point.Y).ToArgb()
                    != unfocused.GetPixel(point.X, point.Y).ToArgb());
                if (!SystemInformation.HighContrast)
                    Assert.DoesNotContain(border, point =>
                    {
                        Color pixel = focused.GetPixel(point.X, point.Y);
                        return pixel.R > pixel.B + 32 && pixel.R > pixel.G + 16;
                    });
                Assert.Equal(ApplicationTheme.Dark, form.SelectedTheme);
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Theory]
    [InlineData((int)FileOperationKind.Delete, 1F)]
    [InlineData((int)FileOperationKind.Delete, 1.5F)]
    [InlineData((int)FileOperationKind.Delete, 2F)]
    [InlineData((int)FileOperationKind.Delete, 2.5F)]
    [InlineData((int)FileOperationKind.DeletePermanently, 1F)]
    [InlineData((int)FileOperationKind.DeletePermanently, 1.5F)]
    [InlineData((int)FileOperationKind.DeletePermanently, 2F)]
    [InlineData((int)FileOperationKind.DeletePermanently, 2.5F)]
    public void DeleteConfirmationDialog_IsDpiAware(
        int operationValue,
        float scale)
    {
        RunOnSta(() =>
        {
            using var form = new DeleteConfirmationDialog(
                (FileOperationKind)operationValue,
                [@"C:\Data\A long report filename that exercises the DPI-aware dialog layout.txt"]);

            Assert.Equal(AutoScaleMode.Dpi, form.AutoScaleMode);
            Assert.Equal(new SizeF(form.DeviceDpi, form.DeviceDpi), form.AutoScaleDimensions);
            Assert.True(form.AutoSize);
            RoundedButton confirm = Assert.IsType<RoundedButton>(
                form.Controls.Find("confirmDelete", true).Single());
            RoundedButton cancel = Assert.IsType<RoundedButton>(
                form.Controls.Find("cancelDelete", true).Single());
            Label question = Assert.IsType<Label>(
                form.Controls.Find("deleteQuestion", true).Single());
            Label details = Assert.IsType<Label>(
                form.Controls.Find("deleteDetails", true).Single());
            Size originalButtonSize = confirm.Size;

            form.Scale(new SizeF(scale, scale));
            form.PerformLayout();

            if (scale > 1F)
            {
                Assert.True(confirm.Width > originalButtonSize.Width);
                Assert.True(confirm.Height > originalButtonSize.Height);
            }
            Assert.True(question.Bottom <= details.Top,
                $"Question {question.Bounds} overlaps details {details.Bounds}.");
            AssertFullyVisible(form, question);
            AssertFullyVisible(form, details);
            AssertFullyVisible(form, confirm);
            AssertFullyVisible(form, cancel);
            Assert.False(confirm.Bounds.IntersectsWith(cancel.Bounds),
                $"Confirm button {confirm.Bounds} overlaps cancel button {cancel.Bounds}.");
        });
    }

    [Fact]
    public void OperationManager_DoesNotStartRejectedDeletion()
    {
        RunOnSta(() =>
        {
            int confirmationRequests = 0;
            FileOperationKind? requestedOperation = null;
            IReadOnlyList<string>? requestedPaths = null;
            using var manager = new OperationManager(
                () => null,
                (operation, paths) =>
                {
                    confirmationRequests++;
                    requestedOperation = operation;
                    requestedPaths = paths;
                    return false;
                });

            Guid? operationId = manager.Start(
                FileOperationKind.Delete,
                [@"C:\Data\report.txt"]);

            Assert.Null(operationId);
            Assert.Equal(1, confirmationRequests);
            Assert.Equal(FileOperationKind.Delete, requestedOperation);
            Assert.Equal([@"C:\Data\report.txt"], requestedPaths);
        });
    }

    [Theory]
    [InlineData((int)FileOperationKind.Delete, 1,
        "Move this item to the Recycle Bin?")]
    [InlineData((int)FileOperationKind.Delete, 3,
        "Move these 3 items to the Recycle Bin?")]
    [InlineData((int)FileOperationKind.DeletePermanently, 1,
        "Permanently delete this item?")]
    [InlineData((int)FileOperationKind.DeletePermanently, 4,
        "Permanently delete these 4 items?")]
    public void DeleteConfirmation_UsesOperationSpecificQuestion(
        int operationValue,
        int itemCount,
        string expected)
    {
        Assert.Equal(expected,
            DeleteConfirmationDialog.CreateQuestion(
                (FileOperationKind)operationValue, itemCount));
    }

    [Fact]
    public void DeleteConfirmation_TreatsNetworkItemsAsPermanent()
    {
        Assert.True(DeleteConfirmationDialog.CanRestoreFromRecycleBin([@"C:\Data\report.txt"]));
        Assert.False(DeleteConfirmationDialog.CanRestoreFromRecycleBin([@"\\server\share\report.txt"]));
        // A mixed selection keeps the stronger warning.
        Assert.False(DeleteConfirmationDialog.CanRestoreFromRecycleBin(
            [@"C:\Data\report.txt", @"\\server\share\report.txt"]));
        Assert.Equal("Permanently delete this item?",
            DeleteConfirmationDialog.CreateQuestion(FileOperationKind.Delete, 1, recycleBinAvailable: false));

        RunOnSta(() =>
        {
            using var dialog = new DeleteConfirmationDialog(
                FileOperationKind.Delete, [@"\\server\share\report.txt"]);
            Assert.Equal("Confirm permanent deletion", dialog.Text);
            Assert.Equal("Permanently delete this item?",
                dialog.Controls.Find("deleteQuestion", true).Single().Text);
            Assert.Contains("cannot be restored from the Recycle Bin",
                dialog.Controls.Find("deleteDetails", true).Single().Text);
        });
    }

    [Theory]
    [InlineData((int)FileOperationKind.DeletePermanently, @"C:\Data\report.txt", true)]
    [InlineData((int)FileOperationKind.Delete, @"\\server\share\report.txt", true)]
    [InlineData((int)FileOperationKind.Delete, @"C:\Data\report.txt", false)]
    public void DeleteConfirmation_PaintsIrreversibleConfirmWithDangerFill(
        int operationValue,
        string path,
        bool expectedDanger)
    {
        RunOnSta(() =>
        {
            foreach (ApplicationTheme theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
            {
                ThemeManager.SetCurrent(theme);
                using var dialog = new DeleteConfirmationDialog((FileOperationKind)operationValue, [path]);
                RoundedButton confirm = Assert.IsType<RoundedButton>(
                    dialog.Controls.Find("confirmDelete", true).Single());
                Assert.Equal(expectedDanger, confirm.Destructive);

                using var bitmap = new Bitmap(confirm.Width, confirm.Height);
                confirm.DrawToBitmap(bitmap, new Rectangle(Point.Empty, confirm.Size));
                Color sample = bitmap.GetPixel(8, confirm.Height / 2);
                Assert.Equal(expectedDanger,
                    sample.ToArgb() == ThemeManager.DangerButton.ToArgb());
            }
            ThemeManager.SetCurrent(ApplicationTheme.Light);
        });
    }

    [Fact]
    public void DefaultRoundedButton_DrawsOnePixelSubtleBorder()
    {
        RunOnSta(() =>
        {
            foreach (ApplicationTheme theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
            {
                ThemeManager.SetCurrent(theme);
                using var dialog = new DeleteConfirmationDialog(
                    FileOperationKind.DeletePermanently, [@"C:\Data\report.txt"]);
                RoundedButton cancel = Assert.IsType<RoundedButton>(
                    dialog.Controls.Find("cancelDelete", true).Single());
                cancel.NotifyDefault(true);

                using var bitmap = new Bitmap(cancel.Width, cancel.Height);
                cancel.DrawToBitmap(bitmap, new Rectangle(Point.Empty, cancel.Size));
                int middle = cancel.Height / 2;
                // Antialiasing slightly softens the edge pixel; the next pixel must be pure fill.
                static int Distance(Color a, Color b) =>
                    Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
                Assert.True(Distance(bitmap.GetPixel(0, middle), ThemeManager.DefaultButtonBorder) < 60,
                    $"Left edge {bitmap.GetPixel(0, middle)} is not the default border colour.");
                Assert.True(Distance(bitmap.GetPixel(1, middle), cancel.BackColor) < 50,
                    $"Left border bleeds into {bitmap.GetPixel(1, middle)}.");
                Assert.Equal(cancel.BackColor.ToArgb(), bitmap.GetPixel(2, middle).ToArgb());
                Assert.True(Distance(bitmap.GetPixel(cancel.Width - 1, middle), ThemeManager.DefaultButtonBorder) < 60,
                    $"Right edge {bitmap.GetPixel(cancel.Width - 1, middle)} is not the default border colour.");
                Assert.True(Distance(bitmap.GetPixel(cancel.Width - 2, middle), cancel.BackColor) < 50,
                    $"Right border bleeds into {bitmap.GetPixel(cancel.Width - 2, middle)}.");
                Assert.Equal(cancel.BackColor.ToArgb(), bitmap.GetPixel(cancel.Width - 3, middle).ToArgb());
            }
            ThemeManager.SetCurrent(ApplicationTheme.Light);
        });
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, threadScope: true);
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void AssertFullyVisible(Control ancestor, Control control)
    {
        Point location = control.Location;
        for (Control? parent = control.Parent;
             parent is not null && parent != ancestor;
             parent = parent.Parent)
        {
            location.Offset(parent.Location);
        }

        var bounds = new Rectangle(location, control.Size);
        Assert.True(ancestor.ClientRectangle.Contains(bounds),
            $"{control.Name} bounds {bounds} exceed the dialog client area "
            + $"{ancestor.ClientRectangle}.");
    }
}

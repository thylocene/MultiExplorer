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

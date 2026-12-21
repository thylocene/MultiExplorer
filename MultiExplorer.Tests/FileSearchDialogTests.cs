using System.Reflection;
using System.Text.Json;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class FileSearchDialogTests
{
    private static readonly string CaptureDirectory = Environment.GetEnvironmentVariable("MULTIEXPLORER_SEARCH_CAPTURE")
        ?? Path.Combine(Path.GetTempPath(), "MultiExplorer.SearchDialogPreview." + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task SemicolonRoots_SurviveInitialFolderBrowseRepeatedSearchAndHistory()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.SearchQuotedRoots.");
        try
        {
            string first = root.CreateSubdirectory("Finance;Archive").FullName;
            string second = root.CreateSubdirectory("Logs").FullName;
            await File.WriteAllTextAsync(Path.Combine(first, "first.txt"), "first");
            await File.WriteAllTextAsync(Path.Combine(second, "second.txt"), "second");
            await RunOnUiAsync(async () =>
            {
                var settings = new AppSettings();
                string formatted = SearchFolders.Format([first, second]);
                using (var dialog = new FileSearchDialog(first, settings, new FileSearchService(),
                    () => { }, (_, _, _, _) => { }))
                {
                    dialog.Show();
                    Assert.Equal(SearchFolders.Format([first]), Find<ComboBox>(dialog, "searchLookIn").Text);
                    dialog.AddSearchFolder(second);
                    Assert.Equal(formatted, Find<ComboBox>(dialog, "searchLookIn").Text);
                    for (int repeat = 0; repeat < 2; repeat++)
                    {
                        await dialog.StartOrToggleAsync();
                        Assert.Equal(2, Find<DataGridView>(dialog, "searchFiles").RowCount);
                        Assert.Equal(formatted, Find<ComboBox>(dialog, "searchLookIn").Text);
                    }
                    Assert.Equal(formatted, settings.SearchFolderHistory![0]);
                    dialog.Close();
                }
                using var reopened = new FileSearchDialog(second, settings, new FileSearchService(),
                    () => { }, (_, _, _, _) => { });
                reopened.Show();
                Find<ComboBox>(reopened, "searchLookIn").SelectedItem = settings.SearchFolderHistory![0];
                await reopened.StartOrToggleAsync();
                Assert.Equal(2, Find<DataGridView>(reopened, "searchFiles").RowCount);
                reopened.Close();
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task SearchPreview_ReusesSharedOfficeCacheAndKeepsTheEngineAfterClosing()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.SearchOfficeCache.");
        try
        {
            string path = Path.Combine(root.FullName, "shared.docx");
            await OfficePreviewFixtures.WriteAsync(path, "docx");
            await using var renderer = new OfficeDocumentRenderer(Path.Combine(AppContext.BaseDirectory,
                "BuiltInViewer", "OfficeRenderer"));
            await using (OfficeDocumentPreview first = await renderer.RenderAsync(path)) { }
            int? process = renderer.ProcessId;
            Assert.NotNull(process);
            await RunOnUiAsync(async () =>
            {
                using var dialog = new FileSearchDialog(root.FullName, new AppSettings { FileViewer = "BuiltIn" },
                    new ControlledService { CompleteImmediately = true, Results = [new(path, 0, 0, [])] },
                    () => { }, (_, _, _, _) => { }, officeRenderer: renderer);
                dialog.Show();
                await dialog.StartOrToggleAsync();
                Find<DataGridView>(dialog, "searchFiles").Rows[0].Selected = true;
                Task preview = (Task)typeof(FileSearchDialog).GetMethod("PreviewSelectedResultAsync",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, null)!;
                await preview.WaitAsync(TimeSpan.FromSeconds(45));
                Assert.Equal(1, renderer.ConversionCount);
                Assert.Equal(1, renderer.CacheHitCount);
                Assert.Equal(process, renderer.ProcessId);
                var controller = (FilePreviewController)typeof(FileSearchDialog)
                    .GetField("_filePreviewController", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
                var viewers = (BuiltInFileViewerManager)typeof(FilePreviewController)
                    .GetField("_builtInViewer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(controller)!;
                var viewer = (BundledFileViewerSession)typeof(BuiltInFileViewerManager)
                    .GetField("_primary", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewers)!;
                Assert.Contains("PDFViewer", viewer.CurrentPreview!.Renderer);
                dialog.Close();
                await controller.DisposeAsync();
            });
            Assert.Equal(process, renderer.ProcessId);
            await using OfficeDocumentPreview next = await renderer.RenderAsync(path);
            Assert.Equal(1, renderer.ConversionCount);
            Assert.Equal(2, renderer.CacheHitCount);
            Assert.True(File.Exists(next.Path));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("*.log", "work AND document")]
    [InlineData("", "")]
    [InlineData("  report  ", " exact phrase ")]
    public async Task CloseAndReopen_RemembersCurrentInputsWithoutStartingSearch(string fileName, string containingText)
    {
        await RunOnUiAsync(() =>
        {
            var settings = new AppSettings
            {
                SearchFileNameHistory = ["*.txt"],
                SearchContentHistory = ["previous query"],
            };
            string? persisted = null;
            var service = new ControlledService();
            using var dialog = CreateDialog(settings, service,
                () => persisted = JsonSerializer.Serialize(settings));
            dialog.Show();
            Assert.Equal("*.txt", Find<ComboBox>(dialog, "searchFileName").Text);
            Assert.Equal("previous query", Find<ComboBox>(dialog, "searchContainingText").Text);
            Find<ComboBox>(dialog, "searchFileName").Text = fileName;
            Find<ComboBox>(dialog, "searchContainingText").Text = containingText;
            dialog.Close();

            Assert.NotNull(persisted);
            AppSettings restored = JsonSerializer.Deserialize<AppSettings>(persisted)!;
            using var reopened = new FileSearchDialog(@"D:\Other", restored, service,
                () => { }, (_, _, _, _) => { });
            Assert.Equal(fileName, Find<ComboBox>(reopened, "searchFileName").Text);
            Assert.Equal(containingText, Find<ComboBox>(reopened, "searchContainingText").Text);
            Assert.Equal(@"D:\Other", Find<ComboBox>(reopened, "searchLookIn").Text);
            Assert.Equal(0, service.Calls);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Space_PreviewsHighlightedResult_RespectsSettingAndLeavesRenameAndModifiersAlone()
    {
        await RunOnUiAsync(async () =>
        {
            var settings = new AppSettings();
            var service = new ControlledService
            {
                CompleteImmediately = true,
                Results = [new(@"C:\Data\a.txt", 0, 0, []), new(@"D:\Other folder\b.txt", 0, 0, [])],
            };
            var previews = new List<string>();
            using var dialog = new FileSearchDialog(@"C:\Data", settings, service, () => { },
                (_, _, _, _) => { }, previewFile: path =>
                {
                    previews.Add(path);
                    return Task.FromResult<QuickLookFailure?>(null);
                });
            dialog.Show();
            var grid = Find<DataGridView>(dialog, "searchFiles");
            settings.QuickLookEnabled = true;
            PressGridKey(grid, Keys.Space);
            Assert.Empty(previews);
            await dialog.StartOrToggleAsync();
            grid.CurrentCell = grid.Rows[1].Cells[1];
            grid.SelectAll();
            settings.QuickLookEnabled = false;
            Assert.False(PressGridKey(grid, Keys.Space).Handled);
            Assert.Empty(previews);
            settings.QuickLookEnabled = true;
            Assert.True(PressGridKey(grid, Keys.Space).SuppressKeyPress);
            Assert.Equal([@"D:\Other folder\b.txt"], previews);
            foreach (Keys modifier in new[] { Keys.Control, Keys.Shift, Keys.Alt })
                Assert.False(PressGridKey(grid, modifier | Keys.Space).Handled);
            Assert.Single(previews);
            grid.ClearSelection();
            PressGridKey(grid, Keys.Space);
            Assert.Single(previews);
            grid.Rows[0].Selected = true;
            PressGridKey(grid, Keys.Space);
            Assert.Equal([@"D:\Other folder\b.txt", @"C:\Data\a.txt"], previews);
            PressGridKey(grid, Keys.F2);
            Assert.True(grid.IsCurrentCellInEditMode);
            Assert.False(PressGridKey(grid, Keys.Space).SuppressKeyPress);
            Assert.Equal(2, previews.Count);
            grid.CancelEdit();
            dialog.Close();
        });
    }

    [Fact]
    public async Task Space_PreviewsWithBuiltInSelectionWhileQuickLookIsDisabled()
    {
        await RunOnUiAsync(async () =>
        {
            var settings = new AppSettings { FileViewer = "BuiltIn", QuickLookEnabled = false };
            string? previewed = null;
            using var dialog = new FileSearchDialog(@"C:\Data", settings,
                new ControlledService { CompleteImmediately = true }, () => { }, (_, _, _, _) => { },
                previewFile: path => { previewed = path; return Task.FromResult<QuickLookFailure?>(null); });
            dialog.Show();
            await dialog.StartOrToggleAsync();
            var grid = Find<DataGridView>(dialog, "searchFiles");
            grid.Rows[0].Selected = true;
            Assert.True(PressGridKey(grid, Keys.Space).SuppressKeyPress);
            Assert.Equal(@"C:\Data\a.txt", previewed);
            dialog.Close();
        });
    }

    [Theory]
    [InlineData((int)QuickLookFailure.NotInstalled, "could not be found")]
    [InlineData((int)QuickLookFailure.NotRunning, "Start QuickLook")]
    [InlineData((int)QuickLookFailure.Unavailable, "communicate with QuickLook")]
    public async Task Space_ExplainsQuickLookFailuresInTheSearchWindow(int failure, string message)
    {
        await RunOnUiAsync(async () =>
        {
            using var dialog = new FileSearchDialog(@"C:\Data", new() { QuickLookEnabled = true },
                new ControlledService { CompleteImmediately = true }, () => { }, (_, _, _, _) => { },
                previewFile: _ => Task.FromResult<QuickLookFailure?>((QuickLookFailure)failure));
            dialog.Show();
            await dialog.StartOrToggleAsync();
            var grid = Find<DataGridView>(dialog, "searchFiles");
            grid.Rows[0].Selected = true;
            Assert.True(PressGridKey(grid, Keys.Space).SuppressKeyPress);
            Assert.Contains(message, Find<Label>(dialog, "searchStatus").Text);
            dialog.Close();
        });
    }

    private static KeyEventArgs PressGridKey(DataGridView grid, Keys key)
    {
        var args = new KeyEventArgs(key);
        typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(grid, [args]);
        return args;
    }

    [Theory]
    [InlineData(FormWindowState.Normal)]
    [InlineData(FormWindowState.Minimized)]
    [InlineData(FormWindowState.Maximized)]
    public async Task CloseAndReopen_RestoresNormalLocationFromPersistedSettings(FormWindowState state)
    {
        await RunOnUiAsync(async () =>
        {
            var settings = new AppSettings();
            string? persisted = null;
            using var dialog = CreateDialog(settings, new ControlledService(),
                () => persisted = JsonSerializer.Serialize(settings));
            dialog.Show();
            Screen screen = Screen.AllScreens.Last();
            dialog.Location = screen.WorkingArea.Location;
            await Task.Delay(80);
            Rectangle working = screen.WorkingArea;
            Point expected = new(working.Left + Math.Min(60, Math.Max(0, working.Width - dialog.Width)),
                working.Top + Math.Min(40, Math.Max(0, working.Height - dialog.Height)));
            dialog.Location = expected;
            int dpi = dialog.DeviceDpi;
            dialog.WindowState = state;
            await Task.Delay(80);
            dialog.Close();

            Assert.NotNull(persisted);
            AppSettings restored = JsonSerializer.Deserialize<AppSettings>(persisted)!;
            Assert.Equal(new SearchDialogPosition(screen.DeviceName,
                expected.X - working.Left, expected.Y - working.Top, dpi), restored.SearchDialogPosition);
            using var reopened = CreateDialog(restored, new ControlledService());
            reopened.Show();
            await Task.Delay(80);
            Assert.Equal(expected, reopened.Location);
            Assert.True(screen.WorkingArea.Contains(reopened.Bounds));
            reopened.Close();
        });
    }

    [Fact]
    public async Task DisconnectedMonitor_FallsBackToOwnerScreen_AndSavesOnOwnerClose()
    {
        await RunOnUiAsync(async () =>
        {
            Screen screen = Screen.AllScreens.Last();
            Rectangle working = screen.WorkingArea;
            using var owner = new Form
            {
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(working.Left + 40, working.Top + 40, 600, 400),
                ShowInTaskbar = false,
            };
            owner.Show();
            var settings = new AppSettings
            {
                SearchDialogPosition = new("disconnected-test-monitor", 20000, -20000, 144),
            };
            int saved = 0;
            using var dialog = CreateDialog(settings, new ControlledService(), () => saved++);
            dialog.Show(owner);
            await Task.Delay(80);
            Assert.Equal(screen.DeviceName, Screen.FromControl(dialog).DeviceName);
            Assert.True(working.Contains(dialog.Bounds));
            owner.Close();
            Assert.Equal(1, saved);
            Assert.Equal(screen.DeviceName, settings.SearchDialogPosition!.MonitorName);
        });
    }

    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.5f, false)]
    [InlineData(2f, false)]
    [InlineData(2.5f, false)]
    [InlineData(1f, true)]
    [InlineData(1.5f, true)]
    [InlineData(2f, true)]
    [InlineData(2.5f, true)]
    public async Task Dialog_FieldsButtonsAndResultsFitSupportedScales(float scale, bool dark)
    {
        await RunOnUiAsync(async () =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
            try
            {
                using var dialog = CreateDialog(new AppSettings(), new ControlledService { CompleteImmediately = true });
                Assert.Equal(AutoScaleMode.Dpi, dialog.AutoScaleMode);
                Assert.Equal(new SizeF(dialog.DeviceDpi, dialog.DeviceDpi), dialog.AutoScaleDimensions);
                dialog.Show();
                dialog.Scale(new SizeF(scale, scale));
                dialog.PerformLayout();
                await Task.Delay(80);
                foreach (string name in new[] { "searchFileName", "searchContainingText", "searchLookIn",
                             "searchBrowse", "searchSubfolders", "searchMatchCase", "searchUseRegex", "searchStart", "searchStop", "searchClose" })
                {
                    Control control = dialog.Controls.Find(name, true).Single();
                    Rectangle bounds = new(dialog.PointToClient(control.PointToScreen(Point.Empty)), control.Size);
                    Assert.True(dialog.ClientRectangle.Contains(bounds), $"{name} is clipped at {scale}: {bounds} in {dialog.ClientRectangle}");
                    if (control is Button button)
                    {
                        Assert.IsType<RoundedButton>(button);
                        Size text = TextRenderer.MeasureText(button.Text, button.Font);
                        Assert.True(button.ClientSize.Width >= text.Width && button.ClientSize.Height >= text.Height);
                    }
                }
                DataGridView files = Find<DataGridView>(dialog, "searchFiles");
                Assert.True(files.Height > 100 * scale);
                Assert.Equal(ThemeManager.Window, files.BackgroundColor);
                Assert.Equal(ThemeManager.Surface, files.ColumnHeadersDefaultCellStyle.BackColor);
                Assert.Equal(2, files.Columns.Count);
                Assert.True(Find<CheckBox>(dialog, "searchSubfolders").Checked);
                Assert.False(Find<CheckBox>(dialog, "searchMatchCase").Checked);
                Assert.False(Find<CheckBox>(dialog, "searchUseRegex").Checked);
                var criteria = Assert.IsAssignableFrom<TabControl>(dialog.Controls.Find("searchCriteria", true).Single());
                Assert.Equal(["Main", "Dates", "Search Syntax"], criteria.TabPages.Cast<TabPage>().Select(page => page.Text));
                Assert.False(Find<RoundedButton>(dialog, "searchStop").Enabled);
                Find<ComboBox>(dialog, "searchFileName").Text = "*.txt";
                Find<ComboBox>(dialog, "searchContainingText").Text = "work AND document";
                await dialog.StartOrToggleAsync();
                if (scale == 1f)
                {
                    string folder = CaptureDirectory;
                    Directory.CreateDirectory(folder);
                    using var bitmap = new Bitmap(dialog.Width, dialog.Height);
                    dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(System.IO.Path.Combine(folder, dark ? "search-dark.png" : "search-light.png"));
                }
                criteria.SelectedIndex = 1;
                await Task.Delay(40);
                foreach (string field in new[] { "Modified", "Created", "Accessed" })
                foreach (string bound in new[] { "After", "Before" })
                {
                    var enabled = Find<CheckBox>(dialog, $"search{field}{bound}Enabled");
                    Assert.False(enabled.Checked);
                    var choose = Find<RoundedButton>(dialog, $"search{field}{bound}Choose");
                    Rectangle bounds = new(criteria.SelectedTab!.PointToClient(choose.PointToScreen(Point.Empty)), choose.Size);
                    Assert.True(criteria.SelectedTab.ClientRectangle.Contains(bounds), $"{choose.Name} clipped at {scale}: {bounds}");
                    Assert.True(choose.Width >= TextRenderer.MeasureText("31/12/2026 23:59:59 …", choose.Font).Width);
                }
                if (scale == 1f)
                {
                    string folder = CaptureDirectory;
                    using var bitmap = new Bitmap(dialog.Width, dialog.Height);
                    dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(folder, dark ? "search-dates-dark.png" : "search-dates-light.png"));
                }
                dialog.Close();
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Fact]
    public async Task StartPauseResumeStop_KeepResultsAndPersistEachHistory()
    {
        await RunOnUiAsync(async () =>
        {
            var settings = new AppSettings();
            var service = new ControlledService();
            int saved = 0;
            using var dialog = CreateDialog(settings, service, () => saved++);
            dialog.Show();
            Find<ComboBox>(dialog, "searchFileName").Text = "*.txt";
            Find<ComboBox>(dialog, "searchContainingText").Text = "work AND document";
            Find<ComboBox>(dialog, "searchLookIn").Text = @"C:\Data;C:\Data\child";
            Task run = dialog.StartOrToggleAsync();
            await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("Pause", Find<RoundedButton>(dialog, "searchStart").Text);
            Assert.True(Find<RoundedButton>(dialog, "searchStop").Enabled);
            Assert.False(Find<ComboBox>(dialog, "searchFileName").Enabled);
            Assert.False(Find<SearchDatesPanel>(dialog, "searchDates").Enabled);
            Assert.Equal(@"C:\Data", Find<ComboBox>(dialog, "searchLookIn").Text);
            await dialog.StartOrToggleAsync();
            Assert.True(service.Pause!.IsPaused);
            Assert.Equal("Resume", Find<RoundedButton>(dialog, "searchStart").Text);
            await dialog.StartOrToggleAsync();
            Assert.False(service.Pause.IsPaused);
            Assert.Equal("Pause", Find<RoundedButton>(dialog, "searchStart").Text);
            await dialog.StartOrToggleAsync();
            dialog.StopSearch();
            await run.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("Start", Find<RoundedButton>(dialog, "searchStart").Text);
            Assert.False(Find<RoundedButton>(dialog, "searchStop").Enabled);
            Assert.True(Find<ComboBox>(dialog, "searchFileName").Enabled);
            Assert.True(Find<SearchDatesPanel>(dialog, "searchDates").Enabled);
            Assert.Equal("0 files", Find<Label>(dialog, "searchSummaryPending").Text);
            Assert.Contains("Stopped", Find<Label>(dialog, "searchSummaryStatus").Text);
            DataGridView files = Find<DataGridView>(dialog, "searchFiles");
            Assert.Equal(1, files.RowCount);
            Assert.Equal("a.txt", files.Rows[0].Cells[0].Value);
            dialog.SelectAllResults();
            await Task.Delay(250);
            Assert.Contains("Line 1", Find<RichTextBox>(dialog, "searchHits").Text);
            Assert.Contains("work", Find<RichTextBox>(dialog, "searchHits").Text);
            AppSettings restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
            Assert.Equal(["*.txt"], restored.SearchFileNameHistory);
            Assert.Equal(["work AND document"], restored.SearchContentHistory);
            Assert.Equal([@"C:\Data"], restored.SearchFolderHistory);
            Assert.Equal("*.txt", restored.SearchLastFileName);
            Assert.Equal("work AND document", restored.SearchLastContainingText);
            Assert.Equal(1, saved);
            dialog.Close();
        });
    }

    [Fact]
    public async Task Dates_UseCalendarAndOptionalTime_ValidateRangesAndResetOnReopen()
    {
        await RunOnUiAsync(async () =>
        {
            var settings = new AppSettings();
            var service = new ControlledService { CompleteImmediately = true };
            using var dialog = CreateDialog(settings, service);
            dialog.Show();
            await dialog.StartOrToggleAsync();
            Assert.Null(service.Options!.Dates);
            var criteria = Assert.IsAssignableFrom<TabControl>(dialog.Controls.Find("searchCriteria", true).Single());
            criteria.SelectedIndex = 1;
            Find<CheckBox>(dialog, "searchModifiedAfterEnabled").Checked = true;
            SelectDate(dialog, "searchModifiedAfterChoose", new(2026, 4, 1), includeTime: false);
            Find<CheckBox>(dialog, "searchModifiedBeforeEnabled").Checked = true;
            SelectDate(dialog, "searchModifiedBeforeChoose", new(2026, 5, 1, 10, 0, 0), includeTime: true);
            // Closing the selector with Cancel must preserve the existing limit.
            SelectDate(dialog, "searchModifiedAfterChoose", new(2099, 1, 1), includeTime: false, accept: false);
            await dialog.StartOrToggleAsync();
            SearchDateRange range = service.Options!.Dates!.Modified;
            Assert.Equal(new DateTime(2026, 4, 1), range.OnOrAfter!.Value);
            Assert.False(range.OnOrAfter.IncludeTime);
            Assert.Equal(new DateTime(2026, 5, 1, 10, 0, 0), range.OnOrBefore!.Value);
            Assert.True(range.OnOrBefore.IncludeTime);
            Assert.Contains("10:00:00", Find<RoundedButton>(dialog, "searchModifiedBeforeChoose").Text);
            Assert.False(service.Options.Dates.Created.IsEnabled);
            Assert.False(service.Options.Dates.LastAccessed.IsEnabled);
            SelectDate(dialog, "searchModifiedBeforeChoose", new(2026, 3, 1), includeTime: false);
            await dialog.StartOrToggleAsync();
            Assert.Equal(2, service.Calls);
            Assert.Contains("Modified", Find<Label>(dialog, "searchStatus").Text);
            Assert.Contains("must not be later", Find<Label>(dialog, "searchStatus").Text);
            Assert.Equal(1, Find<DataGridView>(dialog, "searchFiles").RowCount);
            object[] keyArgs = [Message.Create(dialog.Handle, 0x100, (IntPtr)Keys.F, IntPtr.Zero), Keys.Control | Keys.F];
            typeof(FileSearchDialog).GetMethod("ProcessCmdKey", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(dialog, keyArgs);
            Assert.Equal(0, criteria.SelectedIndex);
            dialog.Close();
            using var reopened = CreateDialog(settings, service);
            Assert.Null(Find<SearchDatesPanel>(reopened, "searchDates").GetRestrictions());
        });
    }

    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.5f, false)]
    [InlineData(2f, false)]
    [InlineData(2.5f, false)]
    [InlineData(1f, true)]
    [InlineData(1.5f, true)]
    [InlineData(2f, true)]
    [InlineData(2.5f, true)]
    public async Task DateTimeSelector_FitsSupportedScalesAndPreservesSeconds(float scale, bool dark)
    {
        await RunOnUiAsync(async () =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
            try
            {
                using var picker = new SearchDateTimeDialog("Modified — On or Before", new(new(2026, 5, 1, 10, 20, 30), true));
                Assert.Equal(AutoScaleMode.Dpi, picker.AutoScaleMode);
                Assert.Equal(new SizeF(picker.DeviceDpi, picker.DeviceDpi), picker.AutoScaleDimensions);
                picker.Show();
                picker.Scale(new SizeF(scale, scale));
                picker.PerformLayout();
                await Task.Delay(60);
                Assert.Equal(new DateTime(2026, 5, 1, 10, 20, 30), picker.SelectedLimit.Value);
                foreach (string name in new[] { "searchCalendar", "searchSelectedDate", "searchIncludeTime", "searchDateTime", "searchDateOK", "searchDateCancel" })
                {
                    Control control = picker.Controls.Find(name, true).Single();
                    Rectangle bounds = new(picker.PointToClient(control.PointToScreen(Point.Empty)), control.Size);
                    Assert.True(picker.ClientRectangle.Contains(bounds), $"{name} clipped at {scale}: {bounds} in {picker.ClientRectangle}");
                    if (control is Button button)
                    {
                        Assert.IsType<RoundedButton>(button);
                        Size text = TextRenderer.MeasureText(button.Text, button.Font);
                        Assert.True(button.Width >= text.Width && button.Height >= text.Height);
                    }
                }
                SearchCalendar calendar = Find<SearchCalendar>(picker, "searchCalendar");
                foreach (Button day in calendar.Controls.OfType<Button>())
                {
                    Size text = TextRenderer.MeasureText(day.Text, day.Font);
                    Assert.True(day.Width >= text.Width && day.Height >= text.Height,
                        $"{day.Name} text clipped at {scale}: {day.Size}, text {text}");
                    Rectangle bounds = new(calendar.PointToClient(day.PointToScreen(Point.Empty)), day.Size);
                    Assert.True(calendar.ClientRectangle.Contains(bounds));
                }
                if (scale == 1f)
                {
                    string folder = CaptureDirectory;
                    Directory.CreateDirectory(folder);
                    using var bitmap = new Bitmap(picker.Width, picker.Height);
                    picker.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(folder, dark ? "date-picker-dark.png" : "date-picker-light.png"));
                }
                Find<CheckBox>(picker, "searchIncludeTime").Checked = false;
                Assert.False(picker.SelectedLimit.IncludeTime);
                Assert.Equal(new DateTime(2026, 5, 1), picker.SelectedLimit.Value);
                Assert.False(Find<MaskedTextBox>(picker, "searchDateTime").Enabled);
                picker.Close();
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    private static void SelectDate(FileSearchDialog owner, string buttonName, DateTime value,
        bool includeTime, bool accept = true)
    {
        Exception? failure = null;
        owner.BeginInvoke(() =>
        {
            SearchDateTimeDialog? picker = null;
            try
            {
                picker = Application.OpenForms.OfType<SearchDateTimeDialog>().Single();
                Find<SearchCalendar>(picker, "searchCalendar").SetDate(value.Date);
                Find<CheckBox>(picker, "searchIncludeTime").Checked = includeTime;
                Find<MaskedTextBox>(picker, "searchDateTime").Text = value.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                Find<RoundedButton>(picker, accept ? "searchDateOK" : "searchDateCancel").PerformClick();
            }
            catch (Exception ex) { failure = ex; }
            finally { picker?.Close(); }
        });
        Find<RoundedButton>(owner, buttonName).PerformClick();
        if (failure is not null) throw failure;
    }

    [Fact]
    public async Task Calendar_HandlesLeapYearsAdjacentMonthsKeyboardAndInvalidTimes()
    {
        await RunOnUiAsync(() =>
        {
            using var picker = new SearchDateTimeDialog("Modified", new(new(2024, 1, 31)));
            picker.Show();
            SearchCalendar calendar = Find<SearchCalendar>(picker, "searchCalendar");
            Find<RoundedButton>(picker, "searchCalendarNext").PerformClick();
            Assert.Equal(new DateTime(2024, 2, 29), calendar.SelectionStart);
            Find<NumericUpDown>(picker, "searchCalendarYear").Value = 2023;
            Assert.Equal(new DateTime(2023, 2, 28), calendar.SelectionStart);
            calendar.SetDate(new(2026, 5, 1));
            RoundedButton previousDay = calendar.Controls.OfType<RoundedButton>()
                .Single(button => button.Tag is DateTime date && date == new DateTime(2026, 4, 30));
            previousDay.PerformClick();
            Assert.Equal(new DateTime(2026, 4, 30), calendar.SelectionStart);
            RoundedButton selected = calendar.Controls.OfType<RoundedButton>()
                .Single(button => button.Tag is DateTime && button.TabStop);
            typeof(Control).GetMethod("OnKeyDown", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(selected, [new KeyEventArgs(Keys.Right)]);
            Assert.Equal(new DateTime(2026, 5, 1), calendar.SelectionStart);
            Assert.Equal("1/05/2026", Find<Label>(picker, "searchSelectedDate").Text);
            calendar.SetDate(new(1753, 1, 1));
            Assert.False(Find<RoundedButton>(picker, "searchCalendarPrevious").Enabled);
            calendar.SetDate(new(9998, 12, 31));
            Assert.False(Find<RoundedButton>(picker, "searchCalendarNext").Enabled);
            Find<CheckBox>(picker, "searchIncludeTime").Checked = true;
            Find<MaskedTextBox>(picker, "searchDateTime").Text = "25:00:00";
            Find<RoundedButton>(picker, "searchDateOK").PerformClick();
            Assert.Equal(DialogResult.None, picker.DialogResult);
            Assert.True(Find<Label>(picker, "searchDateError").Visible);
            Find<MaskedTextBox>(picker, "searchDateTime").Text = "23:59:59";
            Assert.Equal(new DateTime(9998, 12, 31, 23, 59, 59), picker.SelectedLimit.Value);
            picker.Close();
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task CompletedSearch_OpenAndContextActionsUseTheSelectedResultPaths()
    {
        await RunOnUiAsync(async () =>
        {
            var service = new ControlledService { CompleteImmediately = true };
            string? opened = null;
            string[] selected = [];
            using var dialog = new FileSearchDialog(@"C:\Data", new(), service, () => { },
                (paths, _, _, _) => selected = paths.ToArray(), path => opened = path);
            dialog.Show();
            await dialog.StartOrToggleAsync();
            var grid = Find<DataGridView>(dialog, "searchFiles");
            Assert.Equal(1, grid.RowCount);
            Assert.False(Find<RoundedButton>(dialog, "searchStop").Enabled);
            Assert.Contains("Completed", Find<Label>(dialog, "searchSummaryStatus").Text);
            grid.Rows[0].Selected = true;
            typeof(DataGridView).GetMethod("OnCellDoubleClick", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(grid, [new DataGridViewCellEventArgs(0, 0)]);
            Assert.Equal(@"C:\Data\a.txt", opened);
            typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(grid, [new KeyEventArgs(Keys.Shift | Keys.F10)]);
            Assert.Equal([@"C:\Data\a.txt"], selected);
            dialog.SelectAllResults();
            await Task.Delay(250);
            Assert.Contains("a.txt", Find<RichTextBox>(dialog, "searchHits").Text);
            Assert.DoesNotContain("Line 1", Find<RichTextBox>(dialog, "searchHits").Text);
            dialog.Close();
        });
    }

    [Fact]
    public async Task InvalidQuery_DoesNotStartOrClearPreviousHistory()
    {
        await RunOnUiAsync(async () =>
        {
            var service = new ControlledService();
            using var dialog = CreateDialog(new AppSettings { SearchContentHistory = ["previous"] }, service);
            dialog.Show();
            Find<ComboBox>(dialog, "searchContainingText").Text = "work AND";
            await dialog.StartOrToggleAsync();
            Assert.False(service.Started.Task.IsCompleted);
            Assert.Contains("Expected", Find<Label>(dialog, "searchStatus").Text);
            Assert.Equal("Start", Find<RoundedButton>(dialog, "searchStart").Text);
            Assert.Equal("previous", Find<ComboBox>(dialog, "searchContainingText").Items[0]);
            dialog.Close();
        });
    }

    [Fact]
    public async Task RegexOption_ValidatesBeforeClearingResults_AndPersistsWithHistory()
    {
        await RunOnUiAsync(async () =>
        {
            var settings = new AppSettings { SearchUseRegex = true, SearchLastContainingText = "^class" };
            var service = new ControlledService { CompleteImmediately = true };
            using var dialog = CreateDialog(settings, service);
            dialog.Show();
            Assert.True(Find<CheckBox>(dialog, "searchUseRegex").Checked);
            Find<ComboBox>(dialog, "searchContainingText").Text = "^class";
            await dialog.StartOrToggleAsync();
            Assert.NotNull(service.Options!.Content!.RegularExpression);
            Assert.Matches(service.Options.Content.RegularExpression!, "comment\nCLASS");
            Assert.Equal(1, Find<DataGridView>(dialog, "searchFiles").RowCount);
            Find<ComboBox>(dialog, "searchContainingText").Text = "[";
            await dialog.StartOrToggleAsync();
            Assert.Equal(1, service.Calls);
            Assert.Equal(1, Find<DataGridView>(dialog, "searchFiles").RowCount);
            Assert.Contains("Invalid pattern", Find<Label>(dialog, "searchStatus").Text);
            AppSettings restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
            Assert.True(restored.SearchUseRegex);
            Assert.Equal(["^class"], restored.SearchContentHistory);
            dialog.Close();
        });
    }

    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.5f, false)]
    [InlineData(2f, false)]
    [InlineData(2.5f, false)]
    [InlineData(1f, true)]
    [InlineData(1.5f, true)]
    [InlineData(2f, true)]
    [InlineData(2.5f, true)]
    public async Task Hits_HighlightMatchesAcrossThemesAndScales(float scale, bool dark)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.SearchHighlight.");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "a.txt"),
                "// class\r\nCafé 😀 WORK document\t{C:\\folder}\r\nclass actual\r\n// work");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "b.txt"), "A work document.");
            await RunOnUiAsync(async () =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                try
                {
                    using var dialog = new FileSearchDialog(root.FullName, new(), new FileSearchService(),
                        () => { }, (_, _, _, _) => { });
                    dialog.Show();
                    dialog.Scale(new SizeF(scale, scale));
                    var query = Find<ComboBox>(dialog, "searchContainingText");
                    query.Text = "\"work document\" OR class";
                    await dialog.StartOrToggleAsync();
                    dialog.SelectAllResults();
                    var details = Assert.IsAssignableFrom<TabControl>(dialog.Controls.Find("searchDetails", true).Single());
                    details.SelectedIndex = 1;
                    var hits = Find<RichTextBox>(dialog, "searchHits");
                    await WaitForHitPageAsync(dialog);
                    Assert.Equal(["WORK document", "class", "class", "work document"],
                        HighlightedText(hits).Order(StringComparer.Ordinal));
                    Assert.True(hits.ReadOnly);
                    Assert.False(hits.WordWrap);
                    Assert.False(hits.DetectUrls);
                    Assert.True(details.SelectedTab!.ClientRectangle.Contains(new Rectangle(
                        details.SelectedTab.PointToClient(hits.PointToScreen(Point.Empty)), hits.Size)));

                    string rendered = hits.Text;
                    query.Text = "a different query";
                    ThemeManager.SetCurrent(dark ? ApplicationTheme.Light : ApplicationTheme.Dark);
                    dialog.ApplyTheme();
                    Assert.Equal(rendered, hits.Text);
                    Assert.Equal(4, HighlightedText(hits).Length);
                    ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    dialog.ApplyTheme();
                    hits.Select(0, 0);
                    hits.ScrollToCaret();
                    if (scale == 1f)
                    {
                        string folder = CaptureDirectory;
                        Directory.CreateDirectory(folder);
                        using var bitmap = new Bitmap(dialog.Width, dialog.Height);
                        dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                        bitmap.Save(Path.Combine(folder, dark ? "search-hits-dark.png" : "search-hits-light.png"));
                    }

                    Find<CheckBox>(dialog, "searchUseRegex").Checked = true;
                    query.Text = @"(?<=^class )\w+";
                    await dialog.StartOrToggleAsync();
                    dialog.SelectAllResults();
                    await WaitForHitPageAsync(dialog);
                    Assert.Equal(["actual"], HighlightedText(hits));

                    query.Text = "";
                    await dialog.StartOrToggleAsync();
                    dialog.SelectAllResults();
                    await WaitForHitPageAsync(dialog);
                    Assert.Contains("a.txt", hits.Text);
                    Assert.Empty(HighlightedText(hits));
                    dialog.Close();
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Hits_ZeroWidthRegexHighlightsItsLabelAndSelectionClearsFormatting()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.SearchZeroHighlight.");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "a.txt"), "class Example");
            await RunOnUiAsync(async () =>
            {
                using var dialog = new FileSearchDialog(root.FullName, new(),
                    new FileSearchService(), () => { }, (_, _, _, _) => { });
                dialog.Show();
                Find<ComboBox>(dialog, "searchContainingText").Text = "(?=^class)";
                Find<CheckBox>(dialog, "searchUseRegex").Checked = true;
                await dialog.StartOrToggleAsync();
                dialog.SelectAllResults();
                await WaitForHitPageAsync(dialog);
                var hits = Find<RichTextBox>(dialog, "searchHits");
                Assert.Equal(["(zero-width match)"], HighlightedText(hits));
                Find<DataGridView>(dialog, "searchFiles").ClearSelection();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (!hits.Text.StartsWith("Select a result")) await Task.Delay(20, timeout.Token);
                Assert.Empty(HighlightedText(hits));
                dialog.Close();
            });
        }
        finally { root.Delete(true); }
    }

    private static async Task WaitForHitPageAsync(FileSearchDialog dialog)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        // Selection changes are batched by the dialog's timer.
        await Task.Delay(250, timeout.Token);
        Task render = (Task)typeof(FileSearchDialog).GetField("_hitRenderTask", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(dialog)!;
        await render.WaitAsync(timeout.Token);
    }

    private static string[] HighlightedText(RichTextBox hits, bool firstHitOnly = false)
    {
        string text = hits.Text;
        var matches = new List<string>();
        int start = -1;
        int from = firstHitOnly ? text.IndexOf("  Line ", StringComparison.Ordinal) : 0;
        Assert.True(from >= 0);
        int end = firstHitOnly ? text.IndexOf('\n', from) : text.Length;
        if (end < 0) end = text.Length;
        for (int index = from; index <= end; index++)
        {
            bool highlighted = false;
            if (index < end)
            {
                hits.Select(index, 1);
                highlighted = hits.SelectionBackColor.ToArgb() != ThemeManager.Window.ToArgb();
                if (highlighted)
                {
                    Assert.NotEqual(hits.SelectionColor.ToArgb(), hits.SelectionBackColor.ToArgb());
                    Assert.True(hits.SelectionColor.GetBrightness() < 0.2f);
                    Assert.True(hits.SelectionBackColor.GetBrightness() > 0.5f);
                }
            }
            if (highlighted && start < 0) start = index;
            if (!highlighted && start >= 0) { matches.Add(text[start..index]); start = -1; }
        }
        hits.Select(0, 0);
        return matches.ToArray();
    }

    [Fact]
    public async Task HitsPages_ReachEveryMatchAndReleaseTemporaryStorageOnClose()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.SearchPages.");
        try
        {
            await File.WriteAllTextAsync(System.IO.Path.Combine(root.FullName, "many.txt"),
                string.Join('\n', Enumerable.Repeat("work", 350)));
            await RunOnUiAsync(async () =>
            {
                using var dialog = new FileSearchDialog(root.FullName, new(), new FileSearchService(),
                    () => { }, (_, _, _, _) => { });
                dialog.Show();
                Find<ComboBox>(dialog, "searchContainingText").Text = "work";
                await dialog.StartOrToggleAsync();
                dialog.SelectAllResults();
                var details = Assert.IsAssignableFrom<TabControl>(dialog.Controls.Find("searchDetails", true).Single());
                details.SelectedIndex = 1;
                RoundedButton next = Find<RoundedButton>(dialog, "searchNextHits");
                RoundedButton previous = Find<RoundedButton>(dialog, "searchPreviousHits");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (!next.Enabled) await Task.Delay(20, timeout.Token);
                Assert.Contains("Line 1", Find<RichTextBox>(dialog, "searchHits").Text);
                Assert.Equal(["work"], HighlightedText(Find<RichTextBox>(dialog, "searchHits"), firstHitOnly: true));
                next.PerformClick();
                while (!Find<RichTextBox>(dialog, "searchHits").Text.Contains("Line 350"))
                    await Task.Delay(20, timeout.Token);
                Assert.False(next.Enabled);
                Assert.True(previous.Enabled);
                Assert.Equal(["work"], HighlightedText(Find<RichTextBox>(dialog, "searchHits"), firstHitOnly: true));
                previous.PerformClick();
                Assert.Contains("Line 1", Find<RichTextBox>(dialog, "searchHits").Text);
                Assert.Equal(["work"], HighlightedText(Find<RichTextBox>(dialog, "searchHits"), firstHitOnly: true));
                Assert.True(next.Enabled);
                var results = (List<FileSearchResult>)typeof(FileSearchDialog)
                    .GetField("_results", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
                SearchHitArchive archive = Assert.IsType<SearchHitArchive>(Assert.Single(results).HitArchive);
                string path = (string)typeof(SearchHitArchive).GetField("_path", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(archive)!;
                Assert.True(File.Exists(path));
                dialog.Close();
                while (File.Exists(path)) await Task.Delay(20, timeout.Token);
            });
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Rename_UsesInlineEditingAndUpdatesTheSearchResult()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.SearchRename.");
        string original = System.IO.Path.Combine(root.FullName, "original.txt");
        string renamed = System.IO.Path.Combine(root.FullName, "renamed.txt");
        try
        {
            await File.WriteAllTextAsync(original, "work document");
            await RunOnUiAsync(async () =>
            {
                using var dialog = new FileSearchDialog(root.FullName, new(), new FileSearchService(),
                    () => { }, (_, _, _, _) => { });
                dialog.Show();
                await dialog.StartOrToggleAsync();
                var grid = Find<DataGridView>(dialog, "searchFiles");
                Assert.Equal(1, grid.RowCount);
                grid.Rows[0].Selected = true;
                typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(grid, [new KeyEventArgs(Keys.F2)]);
                Assert.True(grid.IsCurrentCellInEditMode);
                var editor = Assert.IsAssignableFrom<TextBox>(grid.EditingControl);
                Assert.Equal("original", editor.SelectedText);
                editor.Text = "renamed.txt";
                Assert.True(grid.EndEdit());
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                while (!Equals(grid.Rows[0].Cells[0].Value, "renamed.txt"))
                    await Task.Delay(20, timeout.Token);
                Assert.True(File.Exists(renamed));
                Assert.False(File.Exists(original));
                Assert.Equal("work document", await File.ReadAllTextAsync(renamed));
                dialog.Close();
            });
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task ShellContextMenu_PreservesSelectionsFromDifferentFolders()
    {
        var root = Directory.CreateTempSubdirectory("MultiExplorer.SearchMenu.");
        try
        {
            string first = System.IO.Path.Combine(root.FullName, "one.txt");
            string second = System.IO.Path.Combine(Directory.CreateDirectory(System.IO.Path.Combine(root.FullName, "child")).FullName, "two.txt");
            await File.WriteAllTextAsync(first, "one");
            await File.WriteAllTextAsync(second, "two");
            await RunOnUiAsync(() =>
            {
                using var owner = new Form();
                owner.Show();
                bool invoked = false;
                Action<NativeMethods.IContextMenu, string[]> callback = (menu, paths) =>
                {
                    Assert.Equal([first, second], paths);
                    IntPtr nativeMenu = NativeMethods.CreatePopupMenu();
                    try { Assert.True(menu.QueryContextMenu(nativeMenu, 0, 1, 0x7fff, NativeMethods.CMF_EXPLORE) >= 0); }
                    finally { NativeMethods.DestroyMenu(nativeMenu); }
                    invoked = true;
                };
                typeof(PanelView).GetMethod("UseShellItemContextMenu", BindingFlags.Static | BindingFlags.NonPublic)!
                    .Invoke(null, [new[] { first, second }, owner, callback, true]);
                Assert.True(invoked);
                owner.Close();
                return Task.CompletedTask;
            });
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(0x100, Keys.Control, true)]
    [InlineData(0x101, Keys.Control, false)]
    [InlineData(0x100, Keys.Control | Keys.Shift, false)]
    [InlineData(0x100, Keys.None, false)]
    public void CtrlF_IsAnApplicationShortcut(int message, Keys modifiers, bool expected) =>
        Assert.Equal(expected, MainForm.GetApplicationShortcut(message, (IntPtr)Keys.F, modifiers) == CommandBar.Cmd.FileSearch);

    private static FileSearchDialog CreateDialog(AppSettings settings, IFileSearchService service, Action? save = null) =>
        new(@"C:\Data", settings, service, save ?? (() => { }), (_, _, _, _) => { });
    private static T Find<T>(Control control, string name) where T : Control =>
        Assert.IsType<T>(control.Controls.Find(name, true).Single());

    private sealed class ControlledService : IFileSearchService
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal SearchPauseGate? Pause { get; private set; }
        internal FileSearchOptions? Options { get; private set; }
        internal int Calls { get; private set; }
        internal bool CompleteImmediately { get; init; }
        internal FileSearchResult[] Results { get; init; } =
            [new(@"C:\Data\a.txt", 20, 2, [new(1, "work", "work document"), new(1, "document", "work document")])];
        public async Task<SearchStatistics> SearchAsync(FileSearchOptions options, SearchPauseGate pause,
            IProgress<SearchUpdate> progress, CancellationToken cancellationToken)
        {
            Pause = pause;
            Options = options;
            Calls++;
            var stats = new SearchStatistics(1, 20, 2, 1, 20, 1, 2, 40, 0, 0, 0, 0, "Searching", TimeSpan.Zero, null);
            progress.Report(new(stats, Results, []));
            Started.TrySetResult();
            try
            {
                if (!CompleteImmediately) await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            { stats = stats with { Status = "Stopped" }; }
            stats = stats with { Pending = 0, Completed = DateTimeOffset.Now,
                Status = CompleteImmediately ? "Completed" : stats.Status };
            progress.Report(new(stats, [], []));
            return stats;
        }
    }

    private static async Task RunOnUiAsync(Func<Task> action)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Application.EnableVisualStyles();
            using var context = new ApplicationContext();
            using var dispatcher = new Control();
            _ = dispatcher.Handle;
            dispatcher.BeginInvoke(async () =>
            {
                try { await action(); complete.TrySetResult(); }
                catch (Exception ex) { complete.TrySetException(ex); }
                finally { context.ExitThread(); }
            });
            Application.Run(context);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}

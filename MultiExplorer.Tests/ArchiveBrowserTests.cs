using System.IO.Compression;
using System.Formats.Tar;
using System.Reflection;
using System.Text.Json;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class ArchiveBrowserTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void SettingIsOptInAndRoundTrips()
    {
        Assert.False(new AppSettings().BrowseArchivesAsFolders);
        Assert.True(JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(
            new AppSettings { BrowseArchivesAsFolders = true }))!.BrowseArchivesAsFolders);
    }

    [Fact]
    public void ArchiveCommandsCannotMutateUnderlyingFilesystem()
    {
        var state = new PaneCommandState(true, true, false, true,
            new("archive.zip", 2, 1, [], SelectionCapabilities.None), true, true, true, ArchiveMode: true);
        foreach (CommandBar.Cmd command in new[] { CommandBar.Cmd.Rename, CommandBar.Cmd.Delete,
            CommandBar.Cmd.Cut, CommandBar.Cmd.Copy, CommandBar.Cmd.Paste, CommandBar.Cmd.NewFolder,
            CommandBar.Cmd.CopyToOtherPane, CommandBar.Cmd.MoveToOtherPane, CommandBar.Cmd.Undo,
            CommandBar.Cmd.Redo, CommandBar.Cmd.ComparePanes, CommandBar.Cmd.TogglePreviewPane })
            Assert.False(state.IsEnabled(command), command.ToString());
        Assert.True(state.CanOpen);
        Assert.True(state.IsEnabled(CommandBar.Cmd.GoToParent));
        Assert.True(state.IsEnabled(CommandBar.Cmd.SelectAll));
        Assert.True(state.IsEnabled(CommandBar.Cmd.Settings));
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    [InlineData(2.5f)]
    public async Task ArchiveControlsRemainVisibleAtSupportedScales(float scale)
    {
        await RunOnStaAsync(async form =>
        {
            using var files = new ArchiveFixture();
            using var browser = new ArchiveBrowserControl(files.ZipPath) { Dock = DockStyle.Fill };
            form.Controls.Add(browser);
            await browser.LoadArchiveAsync();
            form.Scale(new SizeF(scale, scale));
            form.PerformLayout();
            foreach (RoundedButton button in Descendants(browser).OfType<RoundedButton>().Where(button => button.Visible))
            {
                Assert.True(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width);
                Assert.True(button.Parent!.ClientRectangle.Contains(button.Bounds), button.Text);
            }
            Assert.True(browser.Controls.Find("lvEntries", true).Single().Height > 100 * scale);
            using var dialog = new ArchiveExtractDialog(files.Root);
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = new Point(-30000, -30000);
            dialog.Show(form);
            dialog.Scale(new SizeF(scale, scale));
            dialog.PerformLayout();
            Assert.False(dialog.Overwrite);
            foreach (RoundedButton button in Descendants(dialog).OfType<RoundedButton>())
            {
                Assert.True(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width);
                Rectangle bounds = dialog.RectangleToClient(button.RectangleToScreen(button.ClientRectangle));
                Assert.True(dialog.ClientRectangle.Contains(bounds), $"{button.Text}: {bounds}, client {dialog.ClientRectangle}");
            }
            using var settings = new SettingsForm(new SettingsDialogState(ApplicationTheme.Light,
                0, 0, false, true, false, true, false, false, false, BrowseArchivesAsFolders: true), () => { });
            settings.Scale(new SizeF(scale, scale));
            settings.FitHeightToContent();
            Assert.True(settings.BrowseArchivesAsFolders);
            CheckBox option = Assert.IsType<CheckBox>(settings.Controls.Find("chkBrowseArchives", true).Single());
            Assert.True(option.Parent!.ClientRectangle.Contains(option.Bounds));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FoldersNavigateAndUpAtRootClosesArchive(bool useTar)
    {
        await RunOnStaAsync(async form =>
        {
            using var files = new ArchiveFixture();
            string archivePath = useTar ? await files.CreateTarAsync() : files.ZipPath;
            using var browser = new ArchiveBrowserControl(archivePath) { Dock = DockStyle.Fill };
            form.Controls.Add(browser);
            await browser.LoadArchiveAsync();
            Assert.False(browser.IsBusy);
            Assert.Equal(2, browser.ItemCount);
            var list = (ListView)browser.Controls.Find("lvEntries", true).Single();
            Assert.Equal("folder", list.Items[0].Text);
            list.Items[0].Selected = true;
            browser.OpenSelection();
            Assert.Equal(archivePath + "\\folder", browser.DisplayPath);
            Assert.Equal("child.txt", list.Items[0].Text);
            bool closed = false;
            browser.CloseRequested += (_, _) => closed = true;
            browser.GoUp();
            Assert.Equal(archivePath, browser.DisplayPath);
            Assert.False(closed);
            browser.GoUp();
            Assert.True(closed);
        });
    }

    [Theory]
    [InlineData(false, 1f)]
    [InlineData(false, 1.5f)]
    [InlineData(true, 2f)]
    [InlineData(true, 2.5f)]
    public async Task EmptyAreaDoubleClickGoesUpAndClosesAtRoot(bool useTar, float scale)
    {
        await RunOnStaAsync(async form =>
        {
            using var files = new ArchiveFixture();
            string archivePath = useTar ? await files.CreateTarAsync() : files.ZipPath;
            using var browser = new ArchiveBrowserControl(archivePath) { Dock = DockStyle.Fill };
            form.Controls.Add(browser);
            await browser.LoadArchiveAsync();
            form.Scale(new SizeF(scale, scale));
            form.PerformLayout();
            var list = Assert.IsType<ArchiveListView>(browser.Controls.Find("lvEntries", true).Single());
            int closed = 0;
            browser.CloseRequested += (_, _) => closed++;

            // A normal row double-click must still enter the folder, even though
            // opening it changes the rows during native mouse dispatch.
            Rectangle row = list.GetItemRect(0);
            PostDoubleClick(list, new Point(20, row.Top + row.Height / 2));
            await WaitUntilAsync(() => browser.DisplayPath == archivePath + "\\folder");
            Assert.Equal(0, closed);

            var blank = new Point(40, list.ClientSize.Height - 15);
            Assert.Null(list.HitTest(blank).Item);
            list.Items[0].Selected = true;
            PostDoubleClick(list, blank);
            await WaitUntilAsync(() => browser.DisplayPath == archivePath);
            Assert.Equal(0, closed);
            PostDoubleClick(list, blank);
            await WaitUntilAsync(() => closed == 1);
        });
    }

    [Fact]
    public async Task EmptyArchiveDoubleClickIgnoresHeadersAndBusyState()
    {
        await RunOnStaAsync(async form =>
        {
            using var files = new ArchiveFixture();
            string path = Path.Combine(files.Root, "empty.zip");
            using (ZipFile.Open(path, ZipArchiveMode.Create)) { }
            using var browser = new ArchiveBrowserControl(path) { Dock = DockStyle.Fill };
            form.Controls.Add(browser);
            var list = Assert.IsType<ArchiveListView>(browser.Controls.Find("lvEntries", true).Single());
            int closed = 0;
            browser.CloseRequested += (_, _) => closed++;

            void DoubleClickBlank() => NativeMethods.SendMessageI(list.Handle, 0x0203,
                (IntPtr)1, MousePosition(new Point(40, list.ClientSize.Height - 15)));

            DoubleClickBlank(); // Initial loading must block navigation just like Up.
            Assert.Equal(0, closed);
            await browser.LoadArchiveAsync();
            Assert.Equal(0, browser.ItemCount);

            // Exercise the native header, including its unused area.
            IntPtr header = NativeMethods.SendMessageI(list.Handle, NativeMethods.LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
            NativeMethods.SendMessageI(header, 0x0203, (IntPtr)1, MousePosition(new Point(40, 5)));
            NativeMethods.SendMessageI(list.Handle, 0x0203, (IntPtr)1, MousePosition(new Point(40, 5)));
            Assert.Equal(0, closed);

            typeof(ArchiveBrowserControl).GetMethod("StartOperation", PrivateInstance)!.Invoke(browser, null);
            DoubleClickBlank();
            Assert.Equal(0, closed);
            typeof(ArchiveBrowserControl).GetMethod("FinishOperation", PrivateInstance)!.Invoke(browser, null);
            DoubleClickBlank();
            Assert.Equal(1, closed);
        });
    }

    [Fact]
    public async Task NativeSingleAndRangeSelectionsUpdateExtractActions()
    {
        await RunOnStaAsync(async form =>
        {
            using var files = new ArchiveFixture();
            using var browser = new ArchiveBrowserControl(files.ZipPath) { Dock = DockStyle.Fill };
            form.Controls.Add(browser);
            await browser.LoadArchiveAsync();
            var list = (ListView)browser.Controls.Find("lvEntries", true).Single();
            var extract = (RoundedButton)browser.Controls.Find("btnExtractSelected", true).Single();
            ToolStripItem extractMenu = list.ContextMenuStrip!.Items[1];
            Assert.False(extract.Enabled);
            Assert.False(extractMenu.Enabled);

            PostClick(0);
            await WaitUntilAsync(() => browser.SelectionCount == 1);
            await WaitUntilAsync(() => extract.Enabled);
            Assert.Equal(1, browser.SelectionCount);
            Assert.True(extractMenu.Enabled);

            list.SelectedIndices.Clear();
            await WaitUntilAsync(() => !extract.Enabled);
            PostClick(1, NativeMethods.MK_SHIFT);
            await WaitUntilAsync(() => browser.SelectionCount == 2);
            await WaitUntilAsync(() => extract.Enabled);
            Assert.True(extractMenu.Enabled);

            list.SelectedIndices.Clear();
            await WaitUntilAsync(() => !extract.Enabled);
            PostClick(0);
            await WaitUntilAsync(() => browser.SelectionCount == 1);
            PostClick(1, NativeMethods.MK_CONTROL);
            await WaitUntilAsync(() => browser.SelectionCount == 2);
            Assert.Equal(2, browser.SelectionCount);
            Assert.True(extract.Enabled);
            Assert.True(extractMenu.Enabled);

            var selection = new NativeMethods.LVITEMW
            {
                stateMask = NativeMethods.LVIS_SELECTED,
            };
            NativeMethods.SendMessageLv(list.Handle, NativeMethods.LVM_SETITEMSTATE, (IntPtr)(-1), ref selection);
            await WaitUntilAsync(() => !extract.Enabled);
            Assert.Equal(0, browser.SelectionCount);
            Assert.False(extractMenu.Enabled);

            // Native virtual-list range notifications differ from single-item
            // changes. Select every row without calling the browser's commands.
            selection.state = NativeMethods.LVIS_SELECTED;
            NativeMethods.SendMessageLv(list.Handle, NativeMethods.LVM_SETITEMSTATE, (IntPtr)(-1), ref selection);
            await WaitUntilAsync(() => extract.Enabled);
            Assert.Equal(browser.ItemCount, browser.SelectionCount);
            Assert.True(extractMenu.Enabled);

            list.SelectedIndices.Clear();
            await WaitUntilAsync(() => !extract.Enabled);
            Assert.False(extractMenu.Enabled);

            void PostClick(int index, uint modifiers = 0)
            {
                Rectangle bounds = list.GetItemRect(index);
                var position = (IntPtr)((bounds.Top + bounds.Height / 2) << 16 | 20);
                // Queue both halves before pumping so native drag detection
                // can consume the release without waiting for desktop input.
                Assert.True(NativeMethods.PostMessage(list.Handle, 0x0201,
                    (IntPtr)(modifiers | 1), position));
                Assert.True(NativeMethods.PostMessage(list.Handle, 0x0202,
                    (IntPtr)modifiers, position));
            }
        });
    }

    [Fact]
    public async Task ColumnClickUpdatesSortMarkerWithActualRowOrder()
    {
        await RunOnStaAsync(async form =>
        {
            using var files = new ArchiveFixture();
            using (var zip = ZipFile.Open(files.ZipPath, ZipArchiveMode.Update))
            using (var writer = new StreamWriter(zip.CreateEntry("another.txt").Open()))
                writer.Write("a much larger archive entry");
            using var browser = new ArchiveBrowserControl(files.ZipPath) { Dock = DockStyle.Fill };
            form.Controls.Add(browser);
            await browser.LoadArchiveAsync();
            var list = Assert.IsType<ArchiveListView>(browser.Controls.Find("lvEntries", true).Single());
            Assert.Equal(0, list.SortColumnIndex);
            Assert.True(list.SortAscending);
            MethodInfo click = typeof(ListView).GetMethod("OnColumnClick", PrivateInstance)!;
            click.Invoke(list, [new ColumnClickEventArgs(1)]);
            Assert.Equal(1, list.SortColumnIndex);
            Assert.True(list.SortAscending);
            Assert.Equal("root.txt", list.Items[1].Text);
            click.Invoke(list, [new ColumnClickEventArgs(1)]);
            Assert.False(list.SortAscending);
            Assert.Equal("another.txt", list.Items[1].Text);
        });
    }

    [Fact]
    public async Task NativeOpenSelectionUsesArchiveViewAndCloseRestoresFolder()
    {
        await RunOnStaAsync(async form =>
        {
            using var files = new ArchiveFixture();
            using var pane = new PanelView { Dock = DockStyle.Fill };
            form.Controls.Add(pane);
            pane.SetArchiveBrowsing(true);
            pane.Launch([files.Root]);
            ExplorerHost host = pane.GetTabHost(0);
            await WaitUntilAsync(() => host.TryGetFileViewBounds(out _));
            host.SelectItemPath(files.ZipPath);
            await WaitUntilAsync(() =>
            {
                host.RequestSelectionSnapshotRefresh();
                return host.GetSelectedFileSystemPathsSnapshot().Contains(files.ZipPath);
            });
            host.OpenSelection();
            await WaitUntilAsync(() => pane.Controls.OfType<ArchiveBrowserControl>().SingleOrDefault() is { IsBusy: false });
            Assert.True(pane.IsBrowsingArchive);
            var archive = pane.Controls.OfType<ArchiveBrowserControl>().Single();
            var list = Assert.IsType<ArchiveListView>(archive.Controls.Find("lvEntries", true).Single());
            PostDoubleClick(list, new Point(40, list.ClientSize.Height - 15));
            await WaitUntilAsync(() => !pane.IsBrowsingArchive);
            Assert.False(pane.IsBrowsingArchive);
            Assert.True(archive.IsDisposed);
            Assert.Equal(files.Root, pane.CurrentPath());
        });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData((int)ArchiveCompressionMethod.None)]
    [InlineData((int)ArchiveCompressionMethod.Gzip)]
    [InlineData((int)ArchiveCompressionMethod.BZip2)]
    [InlineData((int)ArchiveCompressionMethod.XZ)]
    [InlineData((int)ArchiveCompressionMethod.Zstandard)]
    public async Task PaneActivationKeepsPerTabArchiveStateAndDisablesTransfers(int method)
    {
        await RunOnStaAsync(async form =>
        {
            using var files = new ArchiveFixture();
            string archivePath = method < 0 ? files.ZipPath
                : method == (int)ArchiveCompressionMethod.None ? await files.CreateTarAsync()
                : await files.CreateCompressedTarAsync((ArchiveCompressionMethod)method);
            using var pane = new PanelView { Dock = DockStyle.Fill };
            form.Controls.Add(pane);
            pane.SetArchiveBrowsing(true);
            // Construct tab state without starting an unrelated native Shell browser.
            MethodInfo addHost = typeof(PanelView).GetMethod("AddHostInternal", PrivateInstance)!;
            FieldInfo active = typeof(PanelView).GetField("_active", PrivateInstance)!;
            addHost.Invoke(pane, [files.Root]);
            addHost.Invoke(pane, [files.Root]);
            active.SetValue(pane, 0);
            pane.NavigateTo(archivePath);
            await WaitUntilAsync(() => pane.Controls.OfType<ArchiveBrowserControl>().SingleOrDefault() is { IsBusy: false });
            ArchiveBrowserControl archive = pane.Controls.OfType<ArchiveBrowserControl>().Single();
            Assert.True(pane.IsBrowsingArchive);
            Assert.Null(pane.AvailableFileOperationDestination);
            Assert.True(archive.TryNavigateDisplayPath(archivePath + "\\folder"));
            var list = Assert.IsType<ArchiveListView>(archive.Controls.Find("lvEntries", true).Single());
            Assert.Equal("child.txt", list.Items[0].Text);
            archive.GoUp();
            Assert.Equal(archivePath, archive.DisplayPath);
            list.Items[0].Selected = true;
            archive.OpenSelection();
            Assert.EndsWith("\\folder", archive.DisplayPath);
            pane.PollPath();
            Assert.Contains("folder", archive.DisplayPath);
            Control content = (Control)typeof(PanelView).GetField("_content", PrivateInstance)!.GetValue(pane)!;
            Assert.Equal(content.Bounds, archive.Bounds);
            Assert.False(content.Visible);
            Assert.All(pane.GetAllPaths(), path => Assert.Equal(files.Root, path));
            active.SetValue(pane, 1);
            typeof(PanelView).GetMethod("UpdateArchivePresentation", PrivateInstance)!.Invoke(pane, null);
            Assert.False(pane.IsBrowsingArchive);
            Assert.False(archive.Visible);
            Assert.True(content.Visible);
            active.SetValue(pane, 0);
            typeof(PanelView).GetMethod("UpdateArchivePresentation", PrivateInstance)!.Invoke(pane, null);
            Assert.True(archive.Visible);
            Assert.EndsWith("\\folder", archive.DisplayPath);
            pane.SetArchiveBrowsing(false);
            Assert.False(pane.IsBrowsingArchive);
            Assert.True(archive.IsDisposed);
            Assert.True(content.Visible);
            Assert.Equal(files.Root, pane.AvailableFileOperationDestination);
        });
    }

    private static IEnumerable<Control> Descendants(Control root) => root.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Descendants(child)));

    private static IntPtr MousePosition(Point point) => (IntPtr)((point.Y << 16) | (point.X & 0xffff));

    private static void PostDoubleClick(ListView list, Point point)
    {
        IntPtr position = MousePosition(point);
        // Queue all four messages before pumping: native drag detection can
        // consume each release without waiting for input from the desktop.
        Assert.True(NativeMethods.PostMessage(list.Handle, 0x0201, (IntPtr)1, position));
        Assert.True(NativeMethods.PostMessage(list.Handle, 0x0202, IntPtr.Zero, position));
        Assert.True(NativeMethods.PostMessage(list.Handle, 0x0203, (IntPtr)1, position));
        Assert.True(NativeMethods.PostMessage(list.Handle, 0x0202, IntPtr.Zero, position));
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!predicate()) await Task.Delay(20, timeout.Token);
    }

    private static async Task RunOnStaAsync(Func<Form, Task> action)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    Location = new Point(-30000, -30000), ClientSize = new Size(800, 500),
                    AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi };
                form.Shown += async (_, _) =>
                {
                    try { await action(form); finished.TrySetResult(); }
                    catch (Exception ex) { finished.TrySetException(ex); }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { finished.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class ArchiveFixture : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("MultiExplorer.ArchiveUI.").FullName;
        internal string ZipPath => Path.Combine(Root, "sample.zip");
        internal ArchiveFixture()
        {
            using var zip = ZipFile.Open(ZipPath, ZipArchiveMode.Create);
            using (var writer = new StreamWriter(zip.CreateEntry("folder/child.txt").Open())) writer.Write("child");
            using (var writer = new StreamWriter(zip.CreateEntry("root.txt").Open())) writer.Write("root");
        }
        internal async Task<string> CreateTarAsync()
        {
            string path = Path.Combine(Root, "sample.tar");
            await using var stream = File.Create(path);
            await using var writer = new TarWriter(stream, TarEntryFormat.Pax);
            using var zip = ZipFile.OpenRead(ZipPath);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                await using var data = entry.Open();
                await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "./" + entry.FullName)
                {
                    DataStream = data,
                });
            }
            return path;
        }

        internal async Task<string> CreateCompressedTarAsync(ArchiveCompressionMethod method)
        {
            string source = Path.Combine(Root, "input");
            Directory.CreateDirectory(Path.Combine(source, "folder"));
            await File.WriteAllTextAsync(Path.Combine(source, "folder", "child.txt"), "child");
            await File.WriteAllTextAsync(Path.Combine(source, "root.txt"), "root");
            var options = new ArchiveCreationOptions(ArchiveCreationFormat.Tar, method);
            string path = Path.Combine(Root, "sample" + options.Extension);
            await new ArchiveCreationService().CreateAsync(Directory.GetFileSystemEntries(source),
                path, options, false, null, CancellationToken.None);
            return path;
        }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class Performance155Tests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void DebugApplicationKeepsSymbolsWithJitOptimizationEnabled()
    {
        var debug = typeof(ManagedDetailsListView).Assembly.GetCustomAttribute<DebuggableAttribute>();
        Assert.NotNull(debug);
        Assert.False(debug!.IsJITOptimizerDisabled);
        Assert.True(File.Exists(Path.ChangeExtension(typeof(ManagedDetailsListView).Assembly.Location, ".pdb")));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public Task GroupedLargeFoldersStayVirtualAndNeverExposeHeadersAsFilePaths(bool checks) =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folder = new Folder(30_000);
            using var list = new ManagedDetailsListView((_, _) => Task.FromResult(folder.Snapshot))
                { Dock = DockStyle.Fill, CheckBoxes = checks };
            form.Controls.Add(list);
            list.GroupBy(ManagedDetailsGroupColumn.Name);
            var clock = Stopwatch.StartNew();
            list.ShowDirectory(folder.Path, true);
            await NavigationPolishTests.Until(() => list.HasCompletedLoad(folder.Path));
            Assert.True(list.HasLoadedDirectory(folder.Path));
            Assert.True(list.VirtualMode);
            Assert.False(list.ShowGroups);
            Assert.InRange(list.VirtualListSize, 30_001, 30_026);
            list.SelectAllItems();
            Assert.Equal(30_000, list.SelectedPaths.Count);
            Assert.All(list.SelectedPaths, path => Assert.StartsWith(folder.Path, path));
            Assert.NotNull(list.SelectedPath);
            NativeMethods.SendMessageI(list.Handle, 0x0100, (nint)Keys.Home, 0);
            Assert.NotNull(list.SelectedPath);
            Assert.NotNull(list.FocusedItem!.Tag);
            int cache = ((VirtualListItemCache)typeof(ManagedDetailsListView)
                .GetField("_virtualItemCache", Hidden)!.GetValue(list)!).Count;
            Assert.InRange(cache, 0, 384);
            string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_PERFORMANCE_CAPTURE");
            if (!string.IsNullOrWhiteSpace(captures))
            {
                Directory.CreateDirectory(captures);
                using var image = (Bitmap)typeof(ManagedDetailsListView).GetMethod("CaptureNativeRows", Hidden)!.Invoke(list, null)!;
                image.Save(Path.Combine(captures, $"grouped-{checks}.png"));
            }
            Assert.Equal(30_000, list.FileItemCount);
            output.WriteLine($"30,000 grouped rows, checks={checks}: {clock.Elapsed.TotalMilliseconds:F1} ms; cached native rows={cache}.");
        });

    [Theory]
    [InlineData(false, 96)] [InlineData(false, 144)] [InlineData(false, 192)] [InlineData(false, 240)]
    [InlineData(true, 96)] [InlineData(true, 144)] [InlineData(true, 192)] [InlineData(true, 240)]
    public Task VirtualCheckboxesToggleAndPreserveSelectionAcrossSorting(bool gpu, int dpi) =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folder = new Folder(2000);
            using var list = new ManagedDetailsListView((_, _) => Task.FromResult(folder.Snapshot))
                { Dock = DockStyle.Fill, CheckBoxes = true };
            form.Controls.Add(list);
            using var font = new Font("Segoe UI", 9f * dpi / 96);
            list.Font = font;
            typeof(Control).GetField("_deviceDpi", Hidden)!.SetValue(list, dpi);
            typeof(ManagedDetailsListView).GetMethod("UpdateRowHeight", Hidden)!.Invoke(list, null);
            list.SetDirect3DRendering(gpu);
            list.ShowDirectory(folder.Path, true);
            await NavigationPolishTests.Until(() => list.HasLoadedDirectory(folder.Path) && (!gpu || list.Direct3DRenderingActive));
            Assert.True(list.VirtualMode);
            Assert.True(list.CheckBoxes);
            int y = list.Items[0].Bounds.Top + list.Items[0].Bounds.Height / 2;
            nint point = (nint)((y << 16) | 8);
            PostMessage(list.Handle, 0x0201, 1, point);
            PostMessage(list.Handle, 0x0202, 0, point);
            await NavigationPolishTests.Until(() => list.SelectedPaths.Count == 1);
            string selected = list.SelectedPath!;
            Assert.True(list.Items[0].Checked);
            string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_PERFORMANCE_CAPTURE");
            if (!gpu && dpi is 96 or 240 && !string.IsNullOrWhiteSpace(captures))
            {
                Directory.CreateDirectory(captures);
                using var image = (Bitmap)typeof(ManagedDetailsListView).GetMethod("CaptureNativeRows", Hidden)!.Invoke(list, null)!;
                image.Save(Path.Combine(captures, $"checkboxes-{dpi}.png"));
            }
            list.SetSortState("Name", false);
            await NavigationPolishTests.Until(() => list.Items[0].Tag as string != selected);
            Assert.Equal([selected], list.SelectedPaths);
            list.SelectAllItems();
            Assert.Equal(2000, list.SelectedPaths.Count);
        });

    [Fact]
    public async Task RepeatedItemCountsShareOneResultForEachVisibilityCombination()
    {
        using var folder = new Folder(1000);
        DirectoryItemCount first = folder.Snapshot.CountItems(true, true);
        Assert.Equal(first, folder.Snapshot.CountItems(true, true));
        await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => Task.Run(() =>
            Assert.Equal(first, folder.Snapshot.CountItems(true, true)))));
        var counts = (Array)typeof(DirectorySnapshot).GetField("_counts", Hidden)!.GetValue(folder.Snapshot)!;
        Assert.Equal(1, counts.Cast<object?>().Count(value => value is not null));
    }

    private sealed class Folder : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("MultiExplorer.Performance155.");
        internal string Path => _root.FullName;
        internal DirectorySnapshot Snapshot { get; }
        internal Folder(int count) => Snapshot = new(Path, DateTime.UtcNow, Enumerable.Range(0, count)
            .Select(index => new DirectorySnapshotItem($"{(char)('A' + index % 26)}-file-{index:D6}.txt",
                System.IO.Path.Combine(Path, $"{(char)('A' + index % 26)}-file-{index:D6}.txt"),
                DateTime.Today, DateTime.Today, FileAttributes.Normal, index)).ToArray());
        public void Dispose() => _root.Delete(recursive: true);
    }
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint window, uint message, nint first, nint second);
}

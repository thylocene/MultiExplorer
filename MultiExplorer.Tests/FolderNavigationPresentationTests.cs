namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class FolderNavigationPresentationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnEarlierVisitCannotCompleteANewerLoadOfTheSameFolder(bool direct3D) =>
        PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var folders = new Folders();
            var earlier = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            var current = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            int visits = 0;
            using var list = new ManagedDetailsListView((path, _) => path == folders.First
                ? Interlocked.Increment(ref visits) == 1 ? earlier.Task : current.Task
                : Task.FromResult(Snapshot(path, path == folders.Second ? "middle" : "initial"))) { Dock = DockStyle.Fill };
            owner.Controls.Add(list);
            list.SetDirect3DRendering(direct3D);
            list.ShowDirectory(folders.Third, true);
            await NavigationPolishTests.Until(() => list.HasCompletedLoad(folders.Third)
                && (!direct3D || list.Direct3DRenderingActive));
            list.Items[4].Selected = true;
            int completions = 0;
            list.DirectoryLoadCompleted += (_, path) => { if (path == folders.First) completions++; };
            list.ShowDirectory(folders.First, true);
            Assert.True(list.HasNavigationPresentation(folders.First));
            Assert.Empty(list.SelectedPaths);
            list.ShowDirectory(folders.Second, true);
            await NavigationPolishTests.Until(() => list.HasCompletedLoad(folders.Second));
            list.ShowDirectory(folders.First, true);
            Assert.True(list.IsLoadingDirectory(folders.First));
            earlier.SetResult(Snapshot(folders.First, "obsolete"));
            await Task.Delay(100);
            Assert.True(list.IsLoadingDirectory(folders.First));
            Assert.False(list.HasCompletedLoad(folders.First));
            Assert.Equal(0, completions);
            Assert.True(list.HasNavigationPresentation(folders.First));
            NativeMethods.SendMessageI(list.Handle, 0x0100 /* WM_KEYDOWN */, (nint)Keys.Down, 0);
            Assert.Empty(list.SelectedPaths);

            current.SetResult(Snapshot(folders.First, "current"));
            await NavigationPolishTests.Until(() => list.HasCompletedLoad(folders.First));
            Assert.Equal(1, completions);
            Assert.All(Enumerable.Range(0, list.Items.Count), index => Assert.StartsWith("current", list.Items[index].Text));
            await NavigationPolishTests.Until(() => !list.HasNavigationPresentation(folders.First));
            Assert.False(list.UseWaitCursor);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CancellingAfterResizeAndHidingReleasesTheFrameAndIgnoresLateRows(bool direct3D) =>
        PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var folders = new Folders();
            var pending = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var list = new ManagedDetailsListView((path, _) => path == folders.Second
                ? pending.Task : Task.FromResult(Snapshot(path, "ready"))) { Dock = DockStyle.Fill };
            owner.Controls.Add(list);
            list.SetDirect3DRendering(direct3D);
            list.ShowDirectory(folders.First, true);
            await NavigationPolishTests.Until(() => list.HasCompletedLoad(folders.First)
                && (!direct3D || list.Direct3DRenderingActive));
            list.ShowDirectory(folders.Second, true);
            Assert.True(list.HasNavigationPresentation(folders.Second));
            owner.ClientSize = new(owner.ClientSize.Width + 120, owner.ClientSize.Height + 80);
            list.CancelDirectoryLoad();
            list.Hide();
            pending.SetResult(Snapshot(folders.Second, "cancelled"));
            await Task.Delay(100);
            Assert.False(list.HasLoadedDirectory(folders.Second));
            Assert.False(list.HasCompletedLoad(folders.Second));
            Assert.False(list.HasNavigationPresentation(folders.Second));
            Assert.Null(list.NavigationPresentation.HeldScene);
            Assert.False(Assert.IsType<FolderTransitionSurface>(list.Controls.Find("pnlFolderTransition", false).Single()).HasFrame);
            Assert.False(list.UseWaitCursor);

            list.Show();
            list.ShowDirectory(folders.Third, true);
            await NavigationPolishTests.Until(() => list.HasCompletedLoad(folders.Third));
            Assert.All(Enumerable.Range(0, list.Items.Count), index => Assert.StartsWith("ready", list.Items[index].Text));
            Assert.False(list.UseWaitCursor);
        });

    private static DirectorySnapshot Snapshot(string path, string prefix) => new(path, DateTime.UtcNow,
        Enumerable.Range(0, 600).Select(index => new DirectorySnapshotItem($"{prefix}-{index:D4}.txt",
            Path.Combine(path, $"{prefix}-{index:D4}.txt"), new(2026, 12, 1), new(2026, 12, 1),
            FileAttributes.Normal, index + 1)).ToArray());

    private sealed class Folders : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("MultiExplorer.FolderPresentation.");
        internal string First { get; }
        internal string Second { get; }
        internal string Third { get; }

        internal Folders()
        {
            First = Directory.CreateDirectory(Path.Combine(_root.FullName, "first")).FullName;
            Second = Directory.CreateDirectory(Path.Combine(_root.FullName, "second")).FullName;
            Third = Directory.CreateDirectory(Path.Combine(_root.FullName, "third")).FullName;
        }

        public void Dispose() => _root.Delete(recursive: true);
    }
}

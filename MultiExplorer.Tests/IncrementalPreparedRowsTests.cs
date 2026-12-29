using System.Collections;
using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class IncrementalPreparedRowsTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData("Name", true)] [InlineData("Name", false)]
    [InlineData("Size", true)] [InlineData("Size", false)]
    [InlineData("DateModified", true)] [InlineData("DateModified", false)]
    [InlineData("DateCreated", true)] [InlineData("DateCreated", false)]
    [InlineData("Type", true)] [InlineData("Type", false)]
    [InlineData("Attributes", true)] [InlineData("Attributes", false)]
    [InlineData("Extension", true)] [InlineData("Extension", false)]
    [InlineData("FullPath", true)] [InlineData("FullPath", false)]
    public Task SmallChangesMatchFullPreparationAndStableSort(string column, bool ascending) =>
        PanelInitialLoadingTests.RunOnStaAsync(_ =>
        {
            using var list = new ManagedDetailsListView();
            DirectorySnapshot before = Snapshot();
            object state = SortState(column, ascending);
            object prepared = Prepare(list, before, hidden: false);
            Array initial = Sort(prepared, Entries(prepared), state);
            DirectorySnapshot changed = Change(before);
            object updated = Prepare(list, changed, hidden: false);
            Array actual = Sort(updated, initial, state);
            object fullEntries = typeof(ManagedDetailsListView).GetMethod("BuildEntries", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [changed, false, true, Array.Empty<ManagedDetailsListView.ColumnDefinition>(), CancellationToken.None])!;
            Array expected = FullSort(fullEntries, initial, state);
            Assert.Equal(expected.Cast<object>(), actual.Cast<object>());
            Assert.Contains(actual.Cast<object>(), item => PathOf(item).EndsWith("added.doc", StringComparison.Ordinal));
            Assert.DoesNotContain(actual.Cast<object>(), item => PathOf(item).EndsWith("file-000017.txt", StringComparison.Ordinal));
            Assert.Equal(1200, before.Items.Count);
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public Task AChangedPreviousOrderOrUnknownDeltaBaseUsesTheCompleteSort(bool unknownBase) =>
        PanelInitialLoadingTests.RunOnStaAsync(_ =>
        {
            using var list = new ManagedDetailsListView();
            DirectorySnapshot before = Snapshot();
            object state = SortState("Size", true);
            object prepared = Prepare(list, before, hidden: true);
            Array initial = Sort(prepared, Entries(prepared), state);
            Array reversed = (Array)initial.Clone();
            Array.Reverse(reversed);
            DirectorySnapshot changed = Change(before);
            if (unknownBase) changed = new(changed.Path, changed.CapturedUtc, changed.Items)
            { IncrementalBaseIdentity = -1, ChangedItems = changed.ChangedItems };
            object updated = Prepare(list, changed, hidden: true);
            Assert.Equal(FullSort(Entries(updated), reversed, state).Cast<object>(),
                Sort(updated, reversed, state).Cast<object>());
            return Task.CompletedTask;
        });

    [Fact]
    public Task MetadataRefreshKeepsNativeVirtualRowCountAndSelection() => PanelInitialLoadingTests.RunOnStaAsync(async form =>
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.IncrementalRows.").FullName;
        try
        {
            await Task.Run(() =>
            {
                for (int index = 0; index < 600; index++) File.WriteAllText(Path.Combine(root, $"file-{index:D6}.txt"), "short");
            });
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(root, true);
            await Until(() => list.HasCompletedLoad(root));
            Assert.True(list.VirtualMode);
            list.Items[25].Selected = true;
            list.Items[25].Focused = true;
            using var probe = new RowCountProbe(list.Handle);
            string changed = Path.Combine(root, "file-000100.txt");
            await File.WriteAllTextAsync(changed, new string('x', 16000));
            await Until(() => ((IEnumerable)typeof(ManagedDetailsListView).GetField("_displayEntries", Hidden)!.GetValue(list)!)
                .Cast<object>().Any(item => PathOf(item) == changed && (long)item.GetType().GetProperty("SizeBytes")!.GetValue(item)! == 16000));
            Assert.Equal(0, probe.RowCountChanges);
            Assert.True(list.Items[25].Selected);
            Assert.True(list.Items[25].Focused);
            Assert.Equal(600, list.VirtualListSize);
        }
        finally { Directory.Delete(root, recursive: true); }
    });

    private static DirectorySnapshot Snapshot() => new("synthetic-folder", DateTime.UtcNow,
        Enumerable.Range(0, 1200).Select(index => new DirectorySnapshotItem($"file-{index:D6}.txt",
            $"synthetic-folder\\file-{index:D6}.txt", new DateTime(2026, 11, 1).AddMinutes(index % 11),
            new DateTime(2026, 10, 1).AddMinutes(index % 7),
            (index % 31 == 0 ? FileAttributes.Directory : FileAttributes.Archive)
                | (index % 23 == 0 ? FileAttributes.Hidden : 0),
            index % 31 == 0 ? 0 : index % 17)).ToArray());

    private static DirectorySnapshot Change(DirectorySnapshot before)
    {
        var items = before.Items.ToList();
        var changes = new Dictionary<string, DirectorySnapshotItem?>(StringComparer.OrdinalIgnoreCase);
        DirectorySnapshotItem modified = items[95] with { Length = 1, LastWriteTime = new(2026, 11, 5) };
        changes[modified.FullPath] = items[95] = modified;
        DirectorySnapshotItem shown = items[23] with { Attributes = FileAttributes.Archive };
        changes[shown.FullPath] = items[23] = shown;
        DirectorySnapshotItem hidden = items[9] with { Attributes = FileAttributes.Hidden };
        changes[hidden.FullPath] = items[9] = hidden;
        DirectorySnapshotItem removed = items[17];
        changes[removed.FullPath] = null;
        items.RemoveAt(17);
        var added = new DirectorySnapshotItem("added.doc", "synthetic-folder\\added.doc", new(2026, 11, 1),
            new(2026, 10, 1), FileAttributes.Archive, 1);
        items.Add(added);
        changes[added.FullPath] = added;
        return new(before.Path, DateTime.UtcNow, items)
        { IncrementalBaseIdentity = before.Identity, ChangedItems = changes, FullyScannedUtc = before.FullyScannedUtc };
    }

    private static object Prepare(ManagedDetailsListView list, DirectorySnapshot snapshot, bool hidden) =>
        Invoke(list, "PrepareDirectoryRows", snapshot, hidden, true, Array.Empty<ManagedDetailsListView.ColumnDefinition>(), CancellationToken.None);
    private static object Entries(object prepared) => prepared.GetType().GetProperty("Entries", Hidden)!.GetValue(prepared)!;
    private static Array Sort(object prepared, object previous, object state) =>
        (Array)Invoke(prepared, "GetDisplayOrder", previous, state, new Dictionary<string, int>());
    private static Array FullSort(object entries, object previous, object state) => (Array)typeof(ManagedDetailsListView)
        .GetMethod("BuildDisplayEntries", BindingFlags.Static | BindingFlags.NonPublic)!
        .Invoke(null, [entries, previous, state, new Dictionary<string, int>()])!;
    private static object SortState(string column, bool ascending) => Activator.CreateInstance(
        typeof(ManagedDetailsListView).GetNestedType("DisplaySortState", BindingFlags.NonPublic)!,
        Hidden | BindingFlags.Public, null, [column, ascending, false, null, true], null)!;
    private static object Invoke(object target, string method, params object[] arguments) => target.GetType().GetMethod(method, Hidden)!.Invoke(target, arguments)!;
    private static string PathOf(object row) => (string)row.GetType().GetProperty("FullPath")!.GetValue(row)!;
    private static async Task Until(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!ready()) await Task.Delay(10, timeout.Token);
    }

    private sealed class RowCountProbe : NativeWindow, IDisposable
    {
        internal int RowCountChanges { get; private set; }
        internal RowCountProbe(IntPtr handle) => AssignHandle(handle);
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x102F) RowCountChanges++;
            base.WndProc(ref message);
        }
        public void Dispose() => ReleaseHandle();
    }
}

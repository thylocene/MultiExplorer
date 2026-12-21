using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace MultiExplorer.Tests;

public sealed class PerformanceOptimizationTests
{
    private const BindingFlags HiddenStatic = BindingFlags.Static | BindingFlags.NonPublic;

    [Fact]
    public void BinaryComparison_PreservesRegionsAcrossEqualAndDifferingBlockBoundaries()
    {
        byte[] left = new byte[12289], right = new byte[left.Length];
        right[4095] = right[4096] = right[8191] = right[8192] = right[12288] = 1;
        BinaryComparisonResult result = FileComparisonService.CompareBytes(left, right);

        Assert.Equal(5, result.DifferentBytes);
        Assert.Equal(new[] { 255, 511, 768 }, result.ChangeRows);
        Assert.Equal(0x8000, result.DifferenceMask(255));
        Assert.Equal(1, result.DifferenceMask(256));

        right.AsSpan().Clear();
        right[0] = right[12288] = 1;
        Assert.Equal(new[] { 0, 768 }, FileComparisonService.CompareBytes(left, right).ChangeRows);

        result = FileComparisonService.CompareBytes(left.AsSpan(0, 8192).ToArray(), new byte[12289]);
        Assert.Equal(4097, result.DifferentBytes);
        Assert.Equal(new[] { 512 }, result.ChangeRows);
    }

    [Fact]
    public void BinaryComparison_MatchesByteReferenceForRandomLengthsAndChangePatterns()
    {
        var random = new Random(7283);
        for (int trial = 0; trial < 180; trial++)
        {
            byte[] left = new byte[random.Next(0, 20000)];
            random.NextBytes(left);
            byte[] right = trial % 3 == 0 ? new byte[random.Next(0, 20000)] : (byte[])left.Clone();
            if (trial % 3 == 0) random.NextBytes(right);
            else if (trial % 3 == 1 && right.Length > 0)
                for (int index = 0; index < 3; index++) right[random.Next(right.Length)] ^= 1;

            var expectedStarts = new List<int>();
            long expectedBytes = 0;
            bool previousChanged = false;
            int rowCount = (Math.Max(left.Length, right.Length) + 15) / 16;
            BinaryComparisonResult actual = FileComparisonService.CompareBytes(left, right);
            for (int row = 0; row < rowCount; row++)
            {
                ushort mask = 0;
                for (int column = 0; column < 16; column++)
                {
                    int position = row * 16 + column;
                    if (position >= Math.Max(left.Length, right.Length)) break;
                    if (position >= left.Length || position >= right.Length || left[position] != right[position])
                    {
                        mask |= (ushort)(1 << column);
                        expectedBytes++;
                    }
                }
                Assert.Equal(mask, actual.DifferenceMask(row));
                bool changed = mask != 0;
                if (changed && !previousChanged) expectedStarts.Add(row);
                previousChanged = changed;
            }
            Assert.Equal(expectedBytes, actual.DifferentBytes);
            Assert.Equal(expectedStarts, actual.ChangeRows);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(4097)]
    [InlineData(65537)]
    public void BinaryComparison_HonorsCancellationForEqualBlocks(int length)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            FileComparisonService.CompareBytes(new byte[length], new byte[length], cancellation.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncScan_IncludesHiddenSystemNestedAndEmptyEntries(bool checksums)
    {
        using var folders = new Fixture();
        string left = Directory.CreateDirectory(Path.Combine(folders.Root, "left")).FullName;
        string right = Directory.CreateDirectory(Path.Combine(folders.Root, "right")).FullName;
        Directory.CreateDirectory(Path.Combine(left, "empty"));
        Directory.CreateDirectory(Path.Combine(left, "nested", "empty"));
        string hidden = Path.Combine(left, "hidden.sys");
        await File.WriteAllTextAsync(hidden, "hidden");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
        await File.WriteAllTextAsync(Path.Combine(left, "nested", "data.cs"), "source");
        DateTime stamp = new(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(hidden, stamp);

        FolderComparisonResult result = await FolderComparisonService.CompareAsync(left, right, compareChecksums: checksums);

        Assert.Equal(5, result.LeftItems.Count);
        Assert.Empty(result.RightItems);
        Assert.True(result.LeftItems["empty"].IsDirectory);
        Assert.True(result.LeftItems[Path.Combine("nested", "empty")].IsDirectory);
        Assert.Equal(DateTime.MinValue, result.LeftItems["nested"].LastWriteTimeUtc);
        Assert.Equal(stamp, result.LeftItems["hidden.sys"].LastWriteTimeUtc);
        Assert.Equal(new FileInfo(hidden).Length, result.LeftItems["hidden.sys"].Length);
        Assert.Equal(checksums, result.LeftItems["hidden.sys"].Checksum is not null);
        Assert.All(result.LeftItems.Values, item => Assert.False(item.IsReparsePoint));
    }

    [Fact]
    public async Task SyncScan_RecordsDirectoryJunctionsWithoutTraversingTargetsOrCycles()
    {
        using var folders = new Fixture();
        string left = Directory.CreateDirectory(Path.Combine(folders.Root, "left")).FullName;
        string right = Directory.CreateDirectory(Path.Combine(folders.Root, "right")).FullName;
        await File.WriteAllTextAsync(Path.Combine(right, "outside.txt"), "do not traverse through the link");
        foreach ((string name, string target) in new[] { ("target-link", right), ("cycle", left) })
        {
            string link = Path.Combine(left, name);
            Assert.StartsWith(folders.Root + Path.DirectorySeparatorChar, Path.GetFullPath(link), StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(folders.Root + Path.DirectorySeparatorChar, Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase);
            using Process process = Process.Start(new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("ComSpec")!,
                Arguments = $"/d /c mklink /J \"{link}\" \"{target}\"",
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
            Task<string> standardError = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, (await standardOutput) + (await standardError));
            folders.Links.Add(link);
        }

        FolderComparisonResult result = await FolderComparisonService.CompareAsync(left, right, compareChecksums: true);

        Assert.Equal(2, result.LeftItems.Count);
        Assert.All(result.LeftItems.Values, item =>
        {
            Assert.True(item.IsDirectory);
            Assert.True(item.IsReparsePoint);
            Assert.Equal(0, item.Length);
            Assert.Null(item.Checksum);
        });
        Assert.DoesNotContain(Path.Combine("target-link", "outside.txt"), result.LeftItems.Keys);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("sv-SE")]
    [InlineData("fr-FR")]
    public void PreparedRows_KeepCultureAwareNameOrderAndOrdinalTies(string culture)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            string[] names = ["z.cs", "ä.cs", "I.cs", "ı.cs", "A.cs", "a.cs", "é.cs", "e\u0301.cs"];
            DirectorySnapshot snapshot = BuildSnapshot(names);
            IList rows = BuildRows(snapshot);
            string[] expected = names.Order(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            Assert.Equal(expected, SortNames(rows, rows, "Name"));
            expected = names.Order(StringComparer.OrdinalIgnoreCase)
                .OrderDescending(StringComparer.CurrentCultureIgnoreCase).ToArray();
            Assert.Equal(expected, SortNames(rows, rows, "Name", ascending: false));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void PreparedRows_PreservePreviousMetadataTiesAndGroupPlacement()
    {
        DirectorySnapshot snapshot = BuildSnapshot(["file-z.cs", "folder-b", "file-a.cs", "folder-a"]);
        snapshot = new(snapshot.Path, snapshot.CapturedUtc, snapshot.Items.Select(item =>
            item.Name.StartsWith("folder", StringComparison.Ordinal)
                ? item with { Attributes = FileAttributes.Directory, Length = 0 } : item).ToArray());
        IList rows = BuildRows(snapshot);
        Array previous = Array.CreateInstance(rows[0]!.GetType(), rows.Count);
        string[] previousNames = ["file-z.cs", "file-a.cs", "folder-b", "folder-a"];
        for (int index = 0; index < previousNames.Length; index++)
            previous.SetValue(rows.Cast<object>().Single(row =>
                (string)row.GetType().GetProperty("Name")!.GetValue(row)! == previousNames[index]), index);

        Assert.Equal(new[] { "folder-b", "folder-a", "file-z.cs", "file-a.cs" },
            SortNames(rows, previous, "Size"));
        Assert.Equal(new[] { "file-z.cs", "file-a.cs", "folder-b", "folder-a" },
            SortNames(rows, previous, "Size", group: ManagedDetailsGroupColumn.Size, groupAscending: false));
        Assert.Equal(new[] { "file-z.cs", "file-a.cs", "folder-b", "folder-a" },
            SortNames(rows, previous, "Type", group: ManagedDetailsGroupColumn.Type));
        Assert.Equal(new[] { "file-a.cs", "file-z.cs", "folder-a", "folder-b" },
            SortNames(rows, rows, "Name", foldersWithFiles: true));
    }

    [Theory]
    [InlineData("en-US", false)]
    [InlineData("tr-TR", false)]
    [InlineData("sv-SE", true)]
    public void FilterDisplay_FormatsVisibleValuesWithoutChangingColumnSemantics(string culture, bool directory)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var item = new DirectorySnapshotItem("report.TxT", "not-read-report.TxT", new(2026, 11, 1, 12, 30, 0),
                new(2026, 10, 1, 9, 10, 0), directory ? FileAttributes.Directory : FileAttributes.Archive, 12345);
            string[] ids = ["Name", "Type", "Size", "DateModified", "DateCreated", "Extension", "Attributes", "FullPath", "Unknown"];
            ManagedDetailsListView.ColumnDefinition[] columns = ids.Select(id =>
                new ManagedDetailsListView.ColumnDefinition(id, id, 100, 50)).ToArray();
            IList rows = BuildRows(new("not-read-folder", DateTime.UtcNow, [item]), columns);
            MethodInfo display = rows[0]!.GetType().GetMethod("GetDisplayValue", BindingFlags.Instance | BindingFlags.NonPublic)!;
            string[] expected = columns.Select(column => (string)display.Invoke(rows[0], [column])!).ToArray();
            var cache = new ManagedDetailsListView.RowDisplayValueCache();
            string extension = item.Extension;
            string type = cache.GetType(directory, extension);

            Assert.Equal(expected, ManagedDetailsListView.GetFilterDisplayValues(item, columns, [], type, extension, cache));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData("Size", true)]
    [InlineData("Size", false)]
    [InlineData("DateModified", true)]
    [InlineData("DateCreated", false)]
    [InlineData("Type", true)]
    [InlineData("Attributes", false)]
    [InlineData("Extension", true)]
    public void MetadataSort_KeepsPreviousTiesWhenRowsAreAddedOrRemoved(string column, bool ascending)
    {
        DirectorySnapshot snapshot = BuildSnapshot(["file-z.cs", "folder-b", "file-a.cs", "folder-a", "file-new.cs"]);
        snapshot = new(snapshot.Path, snapshot.CapturedUtc, snapshot.Items.Select(item =>
            item.Name.StartsWith("folder", StringComparison.Ordinal)
                ? item with { Attributes = FileAttributes.Directory, Length = 0 } : item).ToArray());
        IList rows = BuildRows(snapshot);
        Array previous = Array.CreateInstance(rows[0]!.GetType(), 4);
        string[] previousNames = ["folder-a", "file-z.cs", "file-a.cs", "file-z.cs"];
        for (int index = 0; index < previousNames.Length; index++)
            previous.SetValue(rows.Cast<object>().Single(row =>
                (string)row.GetType().GetProperty("Name")!.GetValue(row)! == previousNames[index]), index);

        Assert.Equal(new[] { "folder-a", "folder-b", "file-z.cs", "file-a.cs", "file-new.cs" },
            SortNames(rows, previous, column, ascending));
    }

    [Fact]
    public void MetadataSort_RecognizesPreviousPathsIgnoringCase()
    {
        IList rows = BuildRows(BuildSnapshot(["file-a.cs", "file-z.cs", "file-b.cs"]));
        object earlier = rows[1]!;
        PropertyInfo path = earlier.GetType().GetProperty("FullPath")!;
        path.SetValue(earlier, ((string)path.GetValue(earlier)!).ToUpperInvariant());
        Array previous = Array.CreateInstance(earlier.GetType(), 1);
        previous.SetValue(earlier, 0);
        Assert.Equal(new[] { "file-z.cs", "file-a.cs", "file-b.cs" }, SortNames(rows, previous, "Size"));
    }

    private static DirectorySnapshot BuildSnapshot(string[] names) => new("not-read-folder", DateTime.UtcNow,
        names.Select((name, index) => new DirectorySnapshotItem(name, $"not-read-{index}-{name}",
            new(2026, 10, 1), new(2026, 9, 1), FileAttributes.Archive, 16)).ToArray());

    private static IList BuildRows(DirectorySnapshot snapshot,
        IReadOnlyList<ManagedDetailsListView.ColumnDefinition>? columns = null) =>
        (IList)typeof(ManagedDetailsListView).GetMethod("BuildEntries", HiddenStatic)!
            .Invoke(null, [snapshot, false, true, columns ?? [], CancellationToken.None])!;

    private static string[] SortNames(IList rows, object previous, string column, bool ascending = true,
        bool foldersWithFiles = false, ManagedDetailsGroupColumn? group = null, bool groupAscending = true)
    {
        Type sortType = typeof(ManagedDetailsListView).GetNestedType("DisplaySortState", BindingFlags.NonPublic)!;
        object state = Activator.CreateInstance(sortType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [column, ascending, foldersWithFiles, group, groupAscending], null)!;
        var sorted = (IEnumerable)typeof(ManagedDetailsListView).GetMethod("BuildDisplayEntries", HiddenStatic)!
            .Invoke(null, [rows, previous, state, new Dictionary<string, int>()])!;
        return sorted.Cast<object>().Select(row => (string)row.GetType().GetProperty("Name")!.GetValue(row)!).ToArray();
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("MultiExplorer.SpeedFixes.Tests.");
        internal string Root => _directory.FullName;
        internal List<string> Links { get; } = [];
        public void Dispose()
        {
            foreach (string link in Links) Directory.Delete(link);
            _directory.Delete(recursive: true);
        }
    }
}

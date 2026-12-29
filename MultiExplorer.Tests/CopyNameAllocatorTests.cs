namespace MultiExplorer.Tests;

public sealed class CopyNameAllocatorTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(64)]
    [InlineData(1000)]
    public async Task RepeatedOriginalNames_KeepLowestAvailableSuffixesAndResetBetweenCalls(int count)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.RepeatedCopyNames.");
        try
        {
            foreach (string name in new[] { "same.txt", "same (2).txt", "same (4).txt" })
                await File.WriteAllTextAsync(Path.Combine(root.FullName, name), "existing");
            CopyCandidate[] items = Enumerable.Range(0, count).Select(index =>
                new CopyCandidate(Path.Combine(root.FullName, $"unread-source-{index}", "same.txt"), root.FullName)
                { KeepBoth = true }).ToArray();
            var planned = new CopyCandidate(Path.Combine(root.FullName, "planned", "same (6).txt"), root.FullName);
            Dictionary<CopyCandidate, string> names = CopyNameAllocator.Allocate([.. items, planned], static () => false);
            Dictionary<CopyCandidate, string> repeated = CopyNameAllocator.Allocate([.. items, planned], static () => false);
            Assert.Equal(count, names.Count);
            Assert.Equal(count, names.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            for (int index = 0; index < items.Length; index++)
            {
                int number = index switch { 0 => 3, 1 => 5, _ => index + 5 };
                Assert.Equal($"same ({number}).txt", names[items[index]]);
                Assert.Equal(names[items[index]], repeated[items[index]]);
            }
            Assert.Equal(3, Directory.GetFiles(root.FullName).Length);
            Assert.Equal("existing", await File.ReadAllTextAsync(Path.Combine(root.FullName, "same (2).txt")));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void RepeatedNames_KeepFileAndDottedFolderRulesAndCase()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.CopyNameKinds.");
        try
        {
            CopyCandidate[] items = [
                new(Path.Combine(root.FullName, "one", "report.txt"), root.FullName) { KeepBoth = true },
                new(Path.Combine(root.FullName, "two", "report.txt"), root.FullName) { KeepBoth = true, IsDirectory = true },
                new(Path.Combine(root.FullName, "three", "REPORT.TXT"), root.FullName) { KeepBoth = true },
                new(Path.Combine(root.FullName, "four", "REPORT.TXT"), root.FullName) { KeepBoth = true, IsDirectory = true },
            ];
            Dictionary<CopyCandidate, string> names = CopyNameAllocator.Allocate(items, static () => false);
            Assert.Equal(new[] { "report (2).txt", "report.txt (2)", "REPORT (3).TXT", "REPORT.TXT (3)" },
                items.Select(item => names[item]));
        }
        finally { root.Delete(); }
    }

    [Fact]
    public async Task Suffixes_AreIndependentForEachDestinationAndCancellationDoesNotReserveThem()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.CopyNameDestinations.");
        try
        {
            string first = root.CreateSubdirectory("first").FullName;
            string second = root.CreateSubdirectory("second").FullName;
            await File.WriteAllTextAsync(Path.Combine(first, "same (2).txt"), "keep");
            CopyCandidate[] items = Enumerable.Range(0, 128).Select(index =>
                new CopyCandidate(Path.Combine(root.FullName, $"unread-{index}", "same.txt"), index % 2 == 0 ? first : second)
                { KeepBoth = true }).ToArray();
            int checks = 0;
            Assert.Throws<OperationCanceledException>(() => CopyNameAllocator.Allocate(items, () => ++checks > 10));
            Dictionary<CopyCandidate, string> names = CopyNameAllocator.Allocate(items, static () => false);
            Assert.Equal("same (3).txt", names[items[0]]);
            Assert.Equal("same (2).txt", names[items[1]]);
            Assert.Equal("same (4).txt", names[items[2]]);
            Assert.Equal("same (3).txt", names[items[3]]);
            Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(first, "same (2).txt")));
            Assert.Empty(Directory.GetFiles(second));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void LargeSelection_ReservesExistingAndPlannedNamesAndSupportsCancellation()
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "MultiExplorer.CopyNames.Tests", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var items = new List<CopyCandidate>();
            for (int index = 0; index < 64; index++)
            {
                File.WriteAllText(Path.Combine(root, $"{index}.txt"), "original");
                File.WriteAllText(Path.Combine(root, $"{index} (2).txt"), "numbered original");
                items.Add(new($@"C:\Source\{index}.txt", root) { KeepBoth = true });
                items.Add(new($@"C:\Source\{index} (3).txt", root));
            }
            Dictionary<CopyCandidate, string> names = CopyNameAllocator.Allocate(items, () => false);
            Assert.Equal(64, names.Count);
            for (int index = 0; index < 64; index++) Assert.Equal($"{index} (4).txt", names[items[index * 2]]);
            int checks = 0;
            Assert.Throws<OperationCanceledException>(() => CopyNameAllocator.Allocate(items, () => ++checks > 10));
            Assert.Equal(128, Directory.GetFiles(root).Length);
            Assert.Equal("numbered original", File.ReadAllText(Path.Combine(root, "0 (2).txt")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void FolderNames_WithDotsKeepTheirWholeName()
    {
        var item = new CopyCandidate(@"C:\Source\archive.v1", Path.GetTempPath())
        {
            KeepBoth = true, IsDirectory = true,
        };
        // Use an isolated parent so the expected name cannot depend on user files.
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "MultiExplorer.CopyNames.Tests", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            item = new(item.Source, root) { KeepBoth = true, IsDirectory = true };
            Assert.Equal("archive.v1 (2)", CopyNameAllocator.Allocate([item], () => false)[item]);
        }
        finally { Directory.Delete(root, true); }
    }
}

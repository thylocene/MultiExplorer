namespace MultiExplorer.Tests;

public sealed class CopyNameAllocatorTests
{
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

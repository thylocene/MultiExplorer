namespace MultiExplorer.Tests;

public sealed class FileSystemMetadataTests
{
    [Fact]
    public async Task SelectedRootMetadataPreservesAllTimesAndTrailingDirectoryNames()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.SelectedMetadata.").FullName;
        try
        {
            string path = Path.Combine(root, "sample.txt");
            await File.WriteAllTextAsync(path, "contents");
            var expected = new FileInfo(path);
            FileSystemMetadata actual = FileSystemMetadata.Read(path);
            Assert.Equal(expected.Length, actual.Length);
            Assert.Equal(expected.Attributes, actual.Attributes);
            Assert.Equal(expected.CreationTimeUtc, actual.CreationTimeUtc);
            Assert.Equal(expected.LastWriteTimeUtc, actual.LastWriteTimeUtc);
            Assert.Equal(expected.LastAccessTimeUtc, actual.LastAccessTimeUtc);
            FileSystemMetadata directory = FileSystemMetadata.Read(root + Path.DirectorySeparatorChar);
            Assert.Equal(new DirectoryInfo(root).Name, directory.Name);
            Assert.True(directory.IsDirectory);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task DirectEnumerationPreservesNamesAttributesLengthsAndAllUtcTimes()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.Enumeration.").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "folder"));
            await File.WriteAllTextAsync(Path.Combine(root, "文書.txt"), "unicode contents");
            string hidden = Path.Combine(root, "hidden.txt");
            await File.WriteAllTextAsync(hidden, "hidden");
            File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
            File.SetLastWriteTimeUtc(hidden, new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            File.SetCreationTimeUtc(hidden, new(2019, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            File.SetLastAccessTimeUtc(hidden, new(2021, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
            var expected = new DirectoryInfo(root).EnumerateFileSystemInfos("*", options)
                .ToDictionary(item => item.FullName, StringComparer.Ordinal);
            FileSystemMetadata[] items = FileSystemMetadata.Enumerate(root, options,
                timestamps: FileMetadataTimestamps.All).ToArray();
            Assert.Equal(expected.Count, items.Length);
            foreach (FileSystemMetadata item in items)
            {
                FileSystemInfo info = expected[item.FullPath];
                Assert.Equal(info.Name, item.Name);
                Assert.Equal(info.Attributes, item.Attributes);
                Assert.Equal(info is DirectoryInfo, item.IsDirectory);
                Assert.Equal(info is FileInfo file ? file.Length : 0, item.Length);
                Assert.Equal(info.LastWriteTimeUtc, item.LastWriteTimeUtc);
                Assert.Equal(info.CreationTimeUtc, item.CreationTimeUtc);
                Assert.Equal(info.LastAccessTimeUtc, item.LastAccessTimeUtc);
                Assert.False(item.HasLinkTarget());
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CancelledEnumerationRejectsEvenAnEmptyDirectory()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.EnumerationCancellation.").FullName;
        try
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                FileSystemMetadata.Enumerate(root, new(), cancellation.Token).ToArray());
        }
        finally { Directory.Delete(root); }
    }
}

using System.Security.Cryptography;
using System.Text;

namespace MultiExplorer.Tests;

public sealed class OfficeSnapshotTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(65537)]
    [InlineData(1048579)]
    public async Task Snapshot_PreservesBytesAndContentBasedCacheKeys(int length)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.SnapshotTests.").FullName;
        try
        {
            string source = Path.Combine(root, "source.docx");
            string snapshot = Path.Combine(root, "snapshot.docx");
            byte[] bytes = new byte[length];
            Random.Shared.NextBytes(bytes);
            await File.WriteAllBytesAsync(source, bytes);
            string expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                Path.GetFullPath(source) + "\0" + Convert.ToHexString(SHA256.HashData(bytes)))));
            string key = await OfficeDocumentRenderer.CreateSnapshotAsync(source, snapshot, CancellationToken.None);
            Assert.Equal(expected, key);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(snapshot));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Snapshot_RejectsPrecancelledWorkAndExistingDestinations()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.SnapshotTests.").FullName;
        try
        {
            string source = Path.Combine(root, "source.docx");
            string snapshot = Path.Combine(root, "snapshot.docx");
            await File.WriteAllTextAsync(source, "original");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                OfficeDocumentRenderer.CreateSnapshotAsync(source, snapshot, cancelled.Token));
            Assert.False(File.Exists(snapshot));
            await File.WriteAllTextAsync(snapshot, "keep existing contents");
            await Assert.ThrowsAsync<IOException>(() =>
                OfficeDocumentRenderer.CreateSnapshotAsync(source, snapshot, CancellationToken.None));
            Assert.Equal("keep existing contents", await File.ReadAllTextAsync(snapshot));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}

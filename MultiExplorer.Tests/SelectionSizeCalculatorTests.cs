namespace MultiExplorer.Tests;

public sealed class SelectionSizeCalculatorTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(800, "800 B")]
    [InlineData(1_000, "1.00 KB")]
    [InlineData(2_889, "2.89 KB")]
    [InlineData(1_000_000, "1.00 MB")]
    [InlineData(1_120_000, "1.12 MB")]
    [InlineData(1_000_000_000, "1.00 GB")]
    [InlineData(1_100_000_000, "1.10 GB")]
    public void FormatBytes_UsesDecimalStorageUnits(long bytes, string expected)
    {
        Assert.Equal(expected, SelectionSizeCalculator.FormatBytes(bytes));
    }

    [Theory]
    [InlineData(0, true, 0, 0, "Selected: 0 files (0 B)")]
    [InlineData(1_180_000, true, 4, 0, "Selected: 4 files (1.18 MB)")]
    [InlineData(800, true, 1, 0, "Selected: 1 file (800 B)")]
    [InlineData(2_889, true, 0, 1, "Selected: 1 folder (2.89 KB)")]
    [InlineData(1_120_000, true, 4, 2, "Selected: 4 files, 2 folders (1.12 MB)")]
    [InlineData(800, false, 2, 0, "Selected: 2 files (at least 800 B)")]
    public void FormatSelection_IncludesTopLevelItemCounts(
        long bytes,
        bool isComplete,
        int selectedFileCount,
        int selectedFolderCount,
        string expected)
    {
        var result = new SelectedSizeResult(
            bytes,
            isComplete,
            selectedFileCount,
            selectedFolderCount);

        Assert.Equal(expected, SelectionSizeCalculator.FormatSelection(result));
    }

    [Fact]
    public async Task Calculate_SumsFilesAndSelectedFoldersRecursively()
    {
        string root = CreateTestDirectory();
        string selectedFolder = Directory.CreateDirectory(
            Path.Combine(root, "selected-folder")).FullName;
        string nestedFolder = Directory.CreateDirectory(
            Path.Combine(selectedFolder, "nested")).FullName;
        string selectedFile = Path.Combine(root, "selected.bin");

        try
        {
            await File.WriteAllBytesAsync(
                Path.Combine(selectedFolder, "first.bin"), new byte[800]);
            await File.WriteAllBytesAsync(
                Path.Combine(nestedFolder, "second.bin"), new byte[1_200]);
            await File.WriteAllBytesAsync(selectedFile, new byte[889]);

            SelectedSizeResult result = SelectionSizeCalculator.Calculate(
                [selectedFolder, selectedFile], CancellationToken.None);

            Assert.Equal(2_889, result.Bytes);
            Assert.True(result.IsComplete);
            Assert.Equal(1, result.SelectedFileCount);
            Assert.Equal(1, result.SelectedFolderCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Calculate_DoesNotEnumerateNetworkPaths()
    {
        SelectedSizeResult result = SelectionSizeCalculator.Calculate(
            [@"\\unreachable.invalid\share\folder"], CancellationToken.None);

        Assert.Equal(0, result.Bytes);
        Assert.False(result.IsComplete);
        Assert.Equal(0, result.SelectedFileCount);
        Assert.Equal(0, result.SelectedFolderCount);
    }

    [Fact]
    public async Task Calculate_SharesDriveProbeWithinSelectionAndRefreshesItForNextCalculation()
    {
        string root = CreateTestDirectory();
        try
        {
            string[] paths = Enumerable.Range(0, 40)
                .Select(index => Path.Combine(root, $"selected-{index}.bin")).ToArray();
            foreach (string path in paths) await File.WriteAllBytesAsync(path, new byte[17]);
            int probes = 0;
            bool network = false;
            DriveType Probe(string drive)
            {
                Assert.Equal(Path.GetPathRoot(root), drive, ignoreCase: true);
                probes++;
                return network ? DriveType.Network : DriveType.Fixed;
            }

            SelectedSizeResult local = SelectionSizeCalculator.Calculate(paths, default, Probe);
            Assert.Equal(new SelectedSizeResult(680, true, 40, 0), local);
            Assert.Equal(1, probes);

            network = true;
            SelectedSizeResult mapped = SelectionSizeCalculator.Calculate(paths, default, Probe);
            Assert.Equal(new SelectedSizeResult(0, false, 0, 0), mapped);
            Assert.Equal(2, probes);

            network = false;
            Assert.Equal(local, SelectionSizeCalculator.Calculate(paths, default, Probe));
            Assert.Equal(3, probes);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Calculate_DoesNotRetainFailedDriveProbes()
    {
        string root = CreateTestDirectory();
        try
        {
            string first = Path.Combine(root, "first.bin");
            string second = Path.Combine(root, "second.bin");
            await File.WriteAllBytesAsync(first, new byte[13]);
            await File.WriteAllBytesAsync(second, new byte[29]);
            int probes = 0;
            SelectedSizeResult result = SelectionSizeCalculator.Calculate([first, second], default,
                _ => ++probes == 1 ? throw new IOException("Transient drive probe failure.") : DriveType.Network);

            Assert.Equal(2, probes);
            Assert.Equal(new SelectedSizeResult(13, false, 1, 0), result);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(@"\\unreachable.invalid\share\folder")]
    [InlineData(@"\\?\UNC\unreachable.invalid\share\folder")]
    public void Calculate_SkipsUncPathsBeforeAnyDriveOrMetadataProbe(string path)
    {
        Assert.Equal(new SelectedSizeResult(0, false, 0, 0),
            SelectionSizeCalculator.Calculate([path], default,
                _ => throw new InvalidOperationException("UNC paths must be skipped without a drive probe.")));
    }

    [Fact]
    public void Calculate_SharesMappedDriveProbesByRootWithoutReadingTheirFiles()
    {
        var probes = new List<string>();
        SelectedSizeResult result = SelectionSizeCalculator.Calculate(
            [@"N:\first.bin", @"n:\second.bin", @"M:\third.bin", @"\\?\N:\fourth.bin"], default,
            drive => { probes.Add(drive); return DriveType.Network; });
        Assert.Equal(new SelectedSizeResult(0, false, 0, 0), result);
        Assert.Equal(new[] { @"N:\", @"M:\" }, probes);
    }

    [Fact]
    public async Task Calculate_KeepsMissingEntriesIncompleteAndReadsCurrentFileMetadata()
    {
        string root = CreateTestDirectory();
        try
        {
            string file = Path.Combine(root, "current.bin");
            string folder = Directory.CreateDirectory(Path.Combine(root, "empty-folder")).FullName;
            await File.WriteAllBytesAsync(file, new byte[19]);
            string[] paths = [Path.Combine(root, "missing-file.bin"), file, folder,
                Path.Combine(root, "missing-folder"), "", "  "];
            Assert.Equal(new SelectedSizeResult(19, false, 1, 1),
                SelectionSizeCalculator.Calculate(paths, default));

            await File.WriteAllBytesAsync(file, new byte[73]);
            File.SetAttributes(file, FileAttributes.Hidden);
            Assert.Equal(new SelectedSizeResult(73, false, 1, 1),
                SelectionSizeCalculator.Calculate(paths, default));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Calculate_ObservesCancellationBeforeProbingAnyDrive(bool emptySelection)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        string[] paths = emptySelection ? [] : [@"C:\not-enumerated.bin"];
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SelectionSizeCalculator.Calculate(paths, cancellation.Token,
                _ => throw new InvalidOperationException("Cancellation must precede drive access.")));
    }

    private static string CreateTestDirectory()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "MultiExplorer.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}

using System.Security.Cryptography;
using System.Text;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class TextMergeTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("", "new\n")]
    [InlineData("old\n", "")]
    [InlineData("one\ntwo\nthree\n", "one\nchanged\nthree\n")]
    [InlineData("one\ntwo", "one\ntwo\n")]
    [InlineData("a\na\nb\na\n", "a\nb\na\na\n")]
    [InlineData("one\r\ntwo\r\n", "one\ntwo\n")]
    public void Diff_AlignsLinesAndMergesChangesWithUndo(string leftText, string rightText)
    {
        TextFileDocument left = Document(leftText), right = Document(rightText);
        TextDiffResult diff = TextDiffService.Compare(left.Lines, right.Lines);
        Assert.Equal(Enumerable.Range(0, left.Lines.Length), diff.Rows.Where(row => row.LeftIndex.HasValue).Select(row => row.LeftIndex!.Value));
        Assert.Equal(Enumerable.Range(0, right.Lines.Length), diff.Rows.Where(row => row.RightIndex.HasValue).Select(row => row.RightIndex!.Value));
        var buffer = new TextMergeBuffer(right.Lines);
        foreach (TextDiffBlock block in diff.Blocks.Reverse()) buffer.Apply(block, left.Lines, true, right.PreferredEnding);
        Assert.Empty(TextDiffService.Compare(left.Lines, buffer.Lines).Blocks);
        if (diff.Blocks.Count == 0) return;
        TextMergeLine[] merged = buffer.Lines;
        foreach (TextDiffBlock _ in diff.Blocks) buffer.Undo();
        Assert.Equal(right.Lines, buffer.Lines);
        foreach (TextDiffBlock _ in diff.Blocks) buffer.Redo();
        Assert.Equal(merged, buffer.Lines);
    }

    [Fact]
    public void Diff_RandomizedSequencesProduceMinimalEditsAndCanMergeEitherDirection()
    {
        var random = new Random(1701);
        for (int sample = 0; sample < 150; sample++)
        {
            TextMergeLine[] left = Enumerable.Range(0, random.Next(14)).Select(_ => new TextMergeLine(random.Next(5).ToString(), "\n")).ToArray();
            TextMergeLine[] right = Enumerable.Range(0, random.Next(14)).Select(_ => new TextMergeLine(random.Next(5).ToString(), "\n")).ToArray();
            TextDiffResult diff = TextDiffService.Compare(left, right);
            var costs = new int[left.Length + 1, right.Length + 1];
            for (int i = 0; i <= left.Length; i++) costs[i, 0] = i;
            for (int j = 0; j <= right.Length; j++) costs[0, j] = j;
            for (int i = 1; i <= left.Length; i++)
                for (int j = 1; j <= right.Length; j++)
                    costs[i, j] = left[i - 1].Text == right[j - 1].Text ? costs[i - 1, j - 1]
                        : Math.Min(costs[i - 1, j], costs[i, j - 1]) + 1;
            Assert.Equal(costs[left.Length, right.Length], diff.Blocks.Sum(block => block.LeftCount + block.RightCount));
            var intoRight = new TextMergeBuffer(right);
            var intoLeft = new TextMergeBuffer(left);
            foreach (TextDiffBlock block in diff.Blocks.Reverse())
            {
                intoRight.Apply(block, left, true, "\n");
                intoLeft.Apply(block, right, false, "\n");
            }
            Assert.Equal(left, intoRight.Lines);
            Assert.Equal(right, intoLeft.Lines);
        }
    }

    [Fact]
    public void Diff_HasCancellationAndAWorkLimit()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => TextDiffService.Compare([], [], cancellation.Token));
        TextMergeLine[] lines = Enumerable.Range(0, 3000).Select(i => new TextMergeLine(i.ToString(), "\n")).ToArray();
        Assert.Throws<InvalidOperationException>(() => TextDiffService.Compare(lines, []));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Save_PreservesEncodingBomAndLineEndingsAndRestoresExactOriginal(int encodingKind)
    {
        using var files = new TestFiles();
        Encoding encoding = encodingKind switch
        {
            0 => new UTF8Encoding(false), 1 => new UTF8Encoding(true),
            2 => new UnicodeEncoding(false, true), 3 => new UnicodeEncoding(true, true),
            4 => new UTF32Encoding(false, true), _ => new UTF32Encoding(true, true),
        };
        byte[] original = [.. encoding.GetPreamble(), .. encoding.GetBytes("same\r\nold\r\nlast")];
        await File.WriteAllTextAsync(files.Left, "same\nnew π 😀\nlast", new UTF8Encoding(false));
        await File.WriteAllBytesAsync(files.Right, original);
        TextFileDocument source = await TextMergeFileService.LoadAsync(files.Left);
        TextFileDocument target = await TextMergeFileService.LoadAsync(files.Right);
        var draft = new TextMergeBuffer(target.Lines);
        draft.Apply(Assert.Single(TextDiffService.Compare(source.Lines, target.Lines).Blocks), source.Lines, true, target.PreferredEnding);
        TextMergeBackup backup = await files.Service.SaveAsync(target, source, draft.Lines);
        byte[] expected = [.. encoding.GetPreamble(), .. encoding.GetBytes("same\r\nnew π 😀\r\nlast")];
        Assert.Equal(expected, await File.ReadAllBytesAsync(files.Right));
        Assert.Equal(original, await File.ReadAllBytesAsync(backup.BackupPath));
        Assert.Equal(backup, await files.Service.FindLatestBackupAsync(files.Right));
        Assert.Equal(source.Hash, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(files.Left))));
        await files.Service.RestoreAsync(backup);
        Assert.Equal(original, await File.ReadAllBytesAsync(files.Right));
        Assert.Empty(Directory.EnumerateFiles(files.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Save_RejectsOutsideEditsEvenWithUnchangedSizeAndTimestamp(bool editTarget)
    {
        using var files = new TestFiles();
        await File.WriteAllTextAsync(files.Left, "new\n");
        await File.WriteAllTextAsync(files.Right, "old\n");
        TextFileDocument source = await TextMergeFileService.LoadAsync(files.Left);
        TextFileDocument target = await TextMergeFileService.LoadAsync(files.Right);
        string edited = editTarget ? files.Right : files.Left;
        DateTime time = File.GetLastWriteTimeUtc(edited);
        await File.WriteAllTextAsync(edited, "ext\n");
        File.SetLastWriteTimeUtc(edited, time);
        await Assert.ThrowsAsync<IOException>(() => files.Service.SaveAsync(target, source, source.Lines));
        Assert.Equal(editTarget ? "ext\n" : "old\n", await File.ReadAllTextAsync(files.Right));
        Assert.False(Directory.Exists(files.BackupRoot));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AtomicExternalSaveAtCommit_IsRecoveredForSaveAndRestore(bool restoring, bool raceRecovery)
    {
        using var files = new TestFiles();
        await File.WriteAllTextAsync(files.Left, "new\n");
        await File.WriteAllTextAsync(files.Right, "old\n");
        TextFileDocument source = await TextMergeFileService.LoadAsync(files.Left);
        TextFileDocument target = await TextMergeFileService.LoadAsync(files.Right);
        TextMergeBackup? backup = restoring ? await files.Service.SaveAsync(target, source, source.Lines) : null;
        int replacements = 0;
        var service = new TextMergeFileService(files.BackupRoot, (staged, destination, displaced) =>
        {
            replacements++;
            if (replacements == 1 || raceRecovery && replacements == 2)
            {
                string external = Path.Combine(files.Root, $"external-{replacements}.tmp");
                File.WriteAllText(external, $"external {replacements}\n");
                File.Replace(external, destination, null);
            }
            File.Replace(staged, destination, displaced);
        });

        IOException error = await Assert.ThrowsAsync<IOException>(() => restoring
            ? service.RestoreAsync(backup!) : service.SaveAsync(target, source, source.Lines));

        Assert.Contains("version was restored", error.Message);
        Assert.Equal(raceRecovery ? "external 2\n" : "external 1\n", await File.ReadAllTextAsync(files.Right));
        string[] recovered = Directory.GetFiles(Path.GetDirectoryName(files.Right)!, "*.recovery");
        string[] versions = await Task.WhenAll(recovered.Select(path => File.ReadAllTextAsync(path)));
        Assert.Contains("external 1\n", versions);
        if (raceRecovery) Assert.Contains("external 2\n", versions);
        Assert.Empty(Directory.GetFiles(files.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ConcurrentSave_RecoveryFailureKeepsExternalBytesAndReportsTheirLocation()
    {
        using var files = new TestFiles();
        await File.WriteAllTextAsync(files.Left, "new\n");
        await File.WriteAllTextAsync(files.Right, "old\n");
        TextFileDocument source = await TextMergeFileService.LoadAsync(files.Left);
        TextFileDocument target = await TextMergeFileService.LoadAsync(files.Right);
        int replacements = 0;
        var service = new TextMergeFileService(files.BackupRoot, (staged, destination, displaced) =>
        {
            if (++replacements > 1) throw new IOException("Simulated blocked recovery.");
            string external = Path.Combine(files.Root, "external.tmp");
            File.WriteAllText(external, "external\n");
            File.Replace(external, destination, null);
            File.Replace(staged, destination, displaced);
        });
        IOException error = await Assert.ThrowsAsync<IOException>(() => service.SaveAsync(target, source, source.Lines));
        string recovery = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(files.Right)!, "*.recovery"));
        Assert.Equal("external\n", await File.ReadAllTextAsync(recovery));
        Assert.Contains(recovery, error.Message);
        Assert.Empty(Directory.GetFiles(files.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ConcurrentSave_OversizedReplacementIsPreservedForManualRecovery()
    {
        using var files = new TestFiles();
        await File.WriteAllTextAsync(files.Left, "new\n");
        await File.WriteAllTextAsync(files.Right, "old\n");
        TextFileDocument source = await TextMergeFileService.LoadAsync(files.Left);
        TextFileDocument target = await TextMergeFileService.LoadAsync(files.Right);
        byte[] oversized = new byte[TextMergeFileService.MaximumBytes + 1];
        Array.Fill(oversized, (byte)'x');
        var service = new TextMergeFileService(files.BackupRoot, (staged, destination, displaced) =>
        {
            string external = Path.Combine(files.Root, "external.tmp");
            File.WriteAllBytes(external, oversized);
            File.Replace(external, destination, null);
            File.Replace(staged, destination, displaced);
        });

        IOException error = await Assert.ThrowsAsync<IOException>(() => service.SaveAsync(target, source, source.Lines));

        string recovery = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(files.Right)!, "*.recovery"));
        Assert.Equal(oversized, await File.ReadAllBytesAsync(recovery));
        Assert.Contains(recovery, error.Message);
        Assert.Empty(Directory.GetFiles(files.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task RepeatedExternalSavesAndCancellation_KeepEveryInterveningVersion()
    {
        using var files = new TestFiles();
        using var cancellation = new CancellationTokenSource();
        await File.WriteAllTextAsync(files.Left, "new\n");
        await File.WriteAllTextAsync(files.Right, "old\n");
        TextFileDocument source = await TextMergeFileService.LoadAsync(files.Left);
        TextFileDocument target = await TextMergeFileService.LoadAsync(files.Right);
        var externalVersions = new List<string>();
        var service = new TextMergeFileService(files.BackupRoot, (staged, destination, displaced) =>
        {
            if (externalVersions.Count < 4)
            {
                string content = $"external {externalVersions.Count}\n";
                externalVersions.Add(content);
                string external = Path.Combine(files.Root, "external.tmp");
                File.WriteAllText(external, content);
                File.Replace(external, destination, null);
            }
            File.Replace(staged, destination, displaced);
            cancellation.Cancel();
        });

        await Assert.ThrowsAsync<IOException>(() => service.SaveAsync(target, source, source.Lines, cancellation.Token));

        string[] recovered = Directory.GetFiles(Path.GetDirectoryName(files.Right)!, "*.recovery");
        string[] available = [await File.ReadAllTextAsync(files.Right),
            .. await Task.WhenAll(recovered.Select(path => File.ReadAllTextAsync(path)))];
        Assert.True(externalVersions.Count > 2);
        Assert.All(externalVersions, version => Assert.Contains(version, available));
        Assert.Empty(Directory.GetFiles(files.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Restore_RejectsNewerEditsAndCorruptedBackup()
    {
        using var files = new TestFiles();
        await File.WriteAllTextAsync(files.Left, "new\n");
        await File.WriteAllTextAsync(files.Right, "old\n");
        TextFileDocument source = await TextMergeFileService.LoadAsync(files.Left);
        TextFileDocument target = await TextMergeFileService.LoadAsync(files.Right);
        TextMergeBackup backup = await files.Service.SaveAsync(target, source, source.Lines);
        await File.WriteAllTextAsync(files.Right, "later\n");
        await Assert.ThrowsAsync<IOException>(() => files.Service.RestoreAsync(backup));
        Assert.Equal("later\n", await File.ReadAllTextAsync(files.Right));
        await File.WriteAllBytesAsync(files.Right, source.Encode(source.Lines));
        await File.WriteAllTextAsync(backup.BackupPath, "damaged backup");
        await Assert.ThrowsAsync<IOException>(() => files.Service.RestoreAsync(backup));
        Assert.Equal("new\n", await File.ReadAllTextAsync(files.Right));
    }

    [Fact]
    public async Task Save_ReadOnlyOrCancelledTargetRemainsIntact()
    {
        using var files = new TestFiles();
        await File.WriteAllTextAsync(files.Left, "new\n");
        await File.WriteAllTextAsync(files.Right, "old\n");
        TextFileDocument source = await TextMergeFileService.LoadAsync(files.Left);
        TextFileDocument target = await TextMergeFileService.LoadAsync(files.Right);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.Service.SaveAsync(target, source, source.Lines, cancellation.Token));
        File.SetAttributes(files.Right, FileAttributes.ReadOnly);
        try { await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => files.Service.SaveAsync(target, source, source.Lines)); }
        finally { File.SetAttributes(files.Right, FileAttributes.Normal); }
        Assert.Equal("old\n", await File.ReadAllTextAsync(files.Right));
        Assert.Empty(Directory.EnumerateFiles(files.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Load_RejectsBinaryInvalidUtf8OversizedAndDirectories()
    {
        using var files = new TestFiles();
        await File.WriteAllBytesAsync(files.Left, [0, 1, 2, 3]);
        await Assert.ThrowsAsync<IOException>(() => TextMergeFileService.LoadAsync(files.Left));
        await File.WriteAllBytesAsync(files.Left, [0xFE, 0xFF, 0x00]);
        await Assert.ThrowsAsync<IOException>(() => TextMergeFileService.LoadAsync(files.Left));
        await File.WriteAllBytesAsync(files.Left, new byte[TextMergeFileService.MaximumBytes + 1]);
        await Assert.ThrowsAsync<IOException>(() => TextMergeFileService.LoadAsync(files.Left));
        await Assert.ThrowsAsync<IOException>(() => TextMergeFileService.LoadAsync(files.Root));
    }

    [Fact]
    public async Task Sync_RefreshAfterMergeKeepsOtherActionsAndMakesMergedRowSkip()
    {
        using var files = new TestFiles();
        await File.WriteAllTextAsync(files.Left, "new\n");
        await File.WriteAllTextAsync(files.Right, "old\n");
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(files.Left)!, "other.cs"), "other");
        FolderComparisonResult original = await FolderComparisonService.CompareAsync(Path.GetDirectoryName(files.Left)!, Path.GetDirectoryName(files.Right)!);
        TextFileDocument left = await TextMergeFileService.LoadAsync(files.Left);
        TextFileDocument right = await TextMergeFileService.LoadAsync(files.Right);
        await files.Service.SaveAsync(right, left, left.Lines);
        FolderComparisonResult refreshed = await FolderComparisonService.RefreshFilePairAsync(original, "file.cs");
        await PanelInitialLoadingTests.RunOnStaAsync(_ =>
        {
            using var dialog = new FolderCompareDialog(original.LeftRoot, original.RightRoot,
                (_, _, _) => Task.FromResult<Guid?>(null), _ => Task.FromResult<Guid?>(null));
            dialog.ShowComparisonResult(original);
            var grid = Find<DataGridView>(dialog, "comparisonGrid");
            DataGridViewRow mergedRow = grid.Rows.Cast<DataGridViewRow>().Single(row => ((FolderDifference)row.Tag!).RelativePath == "file.cs");
            DataGridViewRow otherRow = grid.Rows.Cast<DataGridViewRow>().Single(row => ((FolderDifference)row.Tag!).RelativePath == "other.cs");
            mergedRow.Cells[4].Value = "Copy left → right";
            object? otherAction = otherRow.Cells[4].Value;
            grid.CurrentCell = mergedRow.Cells[0];
            Assert.Empty(dialog.Controls.Find("chkTextMerge", true));
            Assert.True(Find<RoundedButton>(dialog, "btnTextCompare").Enabled);
            dialog.ApplyMergedComparison(refreshed, "file.cs");
            Assert.Equal("Skip", mergedRow.Cells[4].Value);
            Assert.Equal(otherAction, otherRow.Cells[4].Value);
            FolderDifference updated = Assert.IsType<FolderDifference>(mergedRow.Tag);
            Assert.Equal(FolderDifferenceKind.Same, updated.Kind);
            Assert.Single(FolderComparisonService.BuildPlan(refreshed, [new(updated, FolderSyncAction.CopyLeftToRight)]));
            Assert.True(Find<RoundedButton>(dialog, "btnTextCompare").Enabled);
            grid.CurrentCell = otherRow.Cells[0];
            Assert.False(Find<RoundedButton>(dialog, "btnTextCompare").Enabled);
            grid.CurrentCell = mergedRow.Cells[0];
            Assert.True(Find<RoundedButton>(dialog, "btnTextCompare").Enabled);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false, 1F)]
    [InlineData(false, 1.5F)]
    [InlineData(false, 2F)]
    [InlineData(false, 2.5F)]
    [InlineData(true, 1F)]
    [InlineData(true, 1.5F)]
    [InlineData(true, 2F)]
    [InlineData(true, 2.5F)]
    public async Task Viewer_AlignsChangesAndKeepsActionsVisibleInBothThemes(bool dark, float scale)
    {
        using var files = new TestFiles();
        await File.WriteAllTextAsync(files.Left, "public class Example\n{\n    string Value = \"new\";\n    // added\n}\n");
        await File.WriteAllTextAsync(files.Right, "public class Example\n{\n    string Value = \"old\";\n}\n");
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var dialog = new TextCompareDialog([new("file.cs", files.Left, files.Right)], 0, files.Service);
                dialog.Show(owner);
                await WaitUntilAsync(() => Find<RoundedButton>(dialog, "btnNextChange").Enabled);
                Assert.Empty(dialog.Controls.Find("btnOpenBackups", true));
                Assert.NotNull(Find<RoundedButton>(dialog, "btnRestoreBackup"));
                using var font = new Font(dialog.Font.FontFamily, dialog.Font.Size * scale);
                dialog.Font = font;
                dialog.Scale(new SizeF(scale, scale));
                dialog.PerformLayout();
                DataGridView leftGrid = Find<DataGridView>(dialog, "dgvLeft");
                DataGridView rightGrid = Find<DataGridView>(dialog, "dgvRight");
                Assert.Equal(leftGrid.RowCount, rightGrid.RowCount);
                Assert.Equal(5, leftGrid.RowCount);
                Assert.Equal(leftGrid.CurrentCell!.RowIndex, rightGrid.CurrentCell!.RowIndex);
                foreach (RoundedButton button in Descendants(dialog).OfType<RoundedButton>())
                {
                    Rectangle bounds = dialog.RectangleToClient(button.RectangleToScreen(button.ClientRectangle));
                    Assert.True(dialog.ClientRectangle.Contains(bounds), $"{button.Name} clipped at {scale * 100}%: {bounds} in {dialog.ClientRectangle}");
                    Assert.True(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width, $"{button.Name} text clipped.");
                }
                string? captureRoot = Environment.GetEnvironmentVariable("MULTIEXPLORER_MERGE_CAPTURE_DIR");
                if (!string.IsNullOrEmpty(captureRoot))
                {
                    Directory.CreateDirectory(captureRoot);
                    using var image = new Bitmap(dialog.Width, dialog.Height);
                    dialog.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                    image.Save(Path.Combine(captureRoot, $"merge-{(dark ? "dark" : "light")}-{scale * 100:0}.png"));
                }
                dialog.Close();
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Fact]
    public async Task Viewer_DraftUndoRedoSaveAndPersistentBackupWorkThroughButtons()
    {
        using var files = new TestFiles();
        await File.WriteAllTextAsync(files.Left, "new\n");
        await File.WriteAllTextAsync(files.Right, "old\n");
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var dialog = new TextCompareDialog([new("file.cs", files.Left, files.Right)], 0, files.Service);
            dialog.Show(owner);
            await WaitUntilAsync(() => Find<RoundedButton>(dialog, "btnUseChange").Enabled);
            Find<RoundedButton>(dialog, "btnUseChange").PerformClick();
            await WaitUntilAsync(() => Find<RoundedButton>(dialog, "btnSave").Enabled);
            Assert.Equal("old\n", await File.ReadAllTextAsync(files.Right));
            Find<RoundedButton>(dialog, "btnUndo").PerformClick();
            await WaitUntilAsync(() => Find<RoundedButton>(dialog, "btnRedo").Enabled);
            Assert.False(dialog.IsDirty);
            Find<RoundedButton>(dialog, "btnRedo").PerformClick();
            await WaitUntilAsync(() => Find<RoundedButton>(dialog, "btnSave").Enabled);
            Find<RoundedButton>(dialog, "btnSave").PerformClick();
            await WaitUntilAsync(() => Find<RoundedButton>(dialog, "btnRestoreBackup").Enabled);
            Assert.False(dialog.IsDirty);
            Assert.Contains("file.cs", dialog.SavedRelativePaths);
            Assert.Equal("new\n", await File.ReadAllTextAsync(files.Right));
            dialog.Close();
            using var reopened = new TextCompareDialog([new("file.cs", files.Left, files.Right)], 0, files.Service);
            reopened.Show(owner);
            await WaitUntilAsync(() => Find<RoundedButton>(reopened, "btnRestoreBackup").Enabled);
            reopened.Close();
        });
    }

    private static TextFileDocument Document(string text) => TextMergeFileService.Decode("test.txt", Encoding.UTF8.GetBytes(text));
    private static T Find<T>(Control parent, string name) where T : Control => (T)parent.Controls.Find(name, true).Single();
    private static IEnumerable<Control> Descendants(Control control) => control.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(Descendants(child)));
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(15, timeout.Token);
    }

    private sealed class TestFiles : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("MultiExplorer.TextMergeTests.");
        internal string Root => _directory.FullName;
        internal string Left { get; }
        internal string Right { get; }
        internal string BackupRoot => Path.Combine(Root, "backups");
        internal TextMergeFileService Service { get; }
        internal TestFiles()
        {
            Left = Path.Combine(Directory.CreateDirectory(Path.Combine(Root, "left")).FullName, "file.cs");
            Right = Path.Combine(Directory.CreateDirectory(Path.Combine(Root, "right")).FullName, "file.cs");
            Service = new(BackupRoot);
        }
        public void Dispose()
        {
            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            if (!Path.GetFullPath(Root).StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Test cleanup must stay in the local temporary directory.");
            _directory.Delete(recursive: true);
        }
    }
}

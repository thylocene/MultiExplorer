namespace MultiExplorer.Tests;

public sealed class FolderMergeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Finalization_RemovesOnlyAnEmptyOriginalFolder(bool remainingFile)
    {
        await FileRenameServiceTests.WithFoldersAsync(async root =>
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "test2")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "test1")).FullName;
            await File.WriteAllTextAsync(Path.Combine(destination, "existing.txt"), "keep existing");
            string originalFile = Path.Combine(source, "new.txt");
            await File.WriteAllTextAsync(originalFile, "new contents");
            var request = new FileOperationRequest
            {
                Kind = FileOperationKind.Move, Sources = [originalFile], Destination = destination,
                MergeSourceDirectory = source,
            };
            FolderMerge.ValidateRequest(request);
            if (!remainingFile) File.Move(originalFile, Path.Combine(destination, "new.txt"));
            var state = new FileOperationState { Status = FileOperationStatus.Running };
            FolderMerge.Finish(request, state);
            Assert.Equal(remainingFile, Directory.Exists(source));
            Assert.Equal(remainingFile, state.Warning is not null);
            Assert.Equal("keep existing", await File.ReadAllTextAsync(Path.Combine(destination, "existing.txt")));
            Assert.Equal("new contents", await File.ReadAllTextAsync(remainingFile ? originalFile : Path.Combine(destination, "new.txt")));
        });
    }

    [Theory]
    [InlineData((int)FileOperationStatus.Cancelled)]
    [InlineData((int)FileOperationStatus.Failed)]
    public async Task InterruptedMerge_KeepsTheOriginalFolder(int status)
    {
        await FileRenameServiceTests.WithFoldersAsync(root =>
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "test2")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "test1")).FullName;
            FolderMerge.Finish(new FileOperationRequest
            {
                Kind = FileOperationKind.Move, Sources = [Path.Combine(source, "previously-moved.txt")],
                Destination = destination, MergeSourceDirectory = source,
            }, new FileOperationState { Status = (FileOperationStatus)status });
            Assert.True(Directory.Exists(source));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task MergeRejectsSourcesOutsideTheOriginalFolder()
    {
        await FileRenameServiceTests.WithFoldersAsync(root =>
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "test2")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "test1")).FullName;
            Assert.Throws<ArgumentException>(() => FolderMerge.ValidateRequest(new FileOperationRequest
            {
                Kind = FileOperationKind.Move, Sources = [Path.Combine(root, "unrelated.txt")],
                Destination = destination, MergeSourceDirectory = source,
            }));
            Assert.True(Directory.Exists(source));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void MergeCompletion_RefreshesTheFolderContainingBothNames()
    {
        var request = new FileOperationRequest
        {
            Kind = FileOperationKind.Move, Sources = [@"C:\temp\test2\file.txt"],
            Destination = @"C:\temp\test1", MergeSourceDirectory = @"C:\temp\test2",
        };
        Assert.True(FileOperationRefreshPolicy.ShouldRefreshFolder(request, @"C:\temp"));
        Assert.True(PanelView.ShouldClearFilterAfterOperation(request, @"C:\temp"));
        Assert.False(FileOperationRefreshPolicy.ShouldRefreshFolder(request, @"C:\unrelated"));
    }
}

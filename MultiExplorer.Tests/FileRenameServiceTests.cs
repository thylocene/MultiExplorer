namespace MultiExplorer.Tests;

public sealed class FileRenameServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NormalRename_ChangesOnlyTheRequestedItem(bool directory)
    {
        await WithFoldersAsync(async root =>
        {
            string source = Path.Combine(root, "original");
            if (directory) Directory.CreateDirectory(source);
            else await File.WriteAllTextAsync(source, "original contents");
            var interaction = new TestRenameInteraction();
            var service = Create(interaction);
            RenameResult result = await service.RenameAsync(source, "renamed");
            Assert.Equal(Path.Combine(root, "renamed"), result.RenamedPath);
            Assert.False(Path.Exists(source));
            Assert.True(Path.Exists(result.RenamedPath));
            Assert.Empty(interaction.Notices);
            Assert.Empty(interaction.Conflicts);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task FileOrTypeConflict_ShowsInformationWithoutChangingEitherItem(bool sourceFolder, bool targetFolder)
    {
        await WithFoldersAsync(async root =>
        {
            string source = Path.Combine(root, "test2");
            string target = Path.Combine(root, "test1");
            if (sourceFolder) Directory.CreateDirectory(source);
            else await File.WriteAllTextAsync(source, "source contents");
            if (targetFolder) Directory.CreateDirectory(target);
            else await File.WriteAllTextAsync(target, "target contents");
            var interaction = new TestRenameInteraction();
            int dispatches = 0;
            var service = new FileRenameService(interaction, (_, _, _) => { dispatches++; return Task.FromResult(true); });
            RenameResult result = await service.RenameAsync(source, "test1");
            Assert.Null(result.RenamedPath);
            Assert.False(result.MergeStarted);
            Assert.Single(interaction.Notices);
            Assert.Contains("already exists", interaction.Notices[0].Message);
            Assert.Empty(interaction.Conflicts);
            Assert.Equal(0, dispatches);
            Assert.True(Path.Exists(source));
            Assert.True(Path.Exists(target));
            if (!sourceFolder) Assert.Equal("source contents", await File.ReadAllTextAsync(source));
            if (!targetFolder) Assert.Equal("target contents", await File.ReadAllTextAsync(target));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FolderConflict_AsksBeforeDispatchingTheMerge(bool confirm)
    {
        await WithFoldersAsync(async root =>
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "test2")).FullName;
            string target = Directory.CreateDirectory(Path.Combine(root, "test1")).FullName;
            await File.WriteAllTextAsync(Path.Combine(source, "source.txt"), "source contents");
            await File.WriteAllTextAsync(Path.Combine(target, "target.txt"), "target contents");
            var interaction = new TestRenameInteraction { ConfirmMerge = confirm };
            int dispatches = 0;
            var service = new FileRenameService(interaction, (from, to, token) =>
            {
                Assert.Equal(source, from);
                Assert.Equal(target, to);
                Assert.False(token.IsCancellationRequested);
                dispatches++;
                return Task.FromResult(true);
            });
            RenameResult result = await service.RenameAsync(source, "test1");
            Assert.Equal(confirm, result.MergeStarted);
            Assert.Equal(confirm ? 1 : 0, dispatches);
            FolderRenameConflict conflict = Assert.Single(interaction.Conflicts);
            Assert.Equal(source, conflict.Source.Path);
            Assert.Equal(target, conflict.Destination.Path);
            Assert.Empty(interaction.Notices);
            Assert.Equal("source contents", await File.ReadAllTextAsync(Path.Combine(source, "source.txt")));
            Assert.Equal("target contents", await File.ReadAllTextAsync(Path.Combine(target, "target.txt")));
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("bad/name")]
    public async Task InvalidName_ShowsInformationAndKeepsTheOriginal(string name)
    {
        await WithFoldersAsync(async root =>
        {
            string source = Path.Combine(root, "original.txt");
            await File.WriteAllTextAsync(source, "contents");
            var interaction = new TestRenameInteraction();
            RenameResult result = await Create(interaction).RenameAsync(source, name);
            Assert.Null(result.RenamedPath);
            Assert.Single(interaction.Notices);
            Assert.Equal("contents", await File.ReadAllTextAsync(source));
        });
    }

    [Fact]
    public async Task CancelledRename_DoesNotAskOrChangeFiles()
    {
        var interaction = new TestRenameInteraction();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        RenameResult result = await Create(interaction).RenameAsync(@"C:\not-accessed.txt", "new.txt", cancellation.Token);
        Assert.Null(result.RenamedPath);
        Assert.Empty(interaction.Notices);
        Assert.Empty(interaction.Conflicts);
    }

    private static FileRenameService Create(TestRenameInteraction interaction) =>
        new(interaction, static (_, _, _) => throw new InvalidOperationException("Unexpected merge operation."));

    internal static async Task WithFoldersAsync(Func<string, Task> action)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.RenameConflicts.");
        try { await action(root.FullName); }
        finally { DirectorySnapshotCache.Invalidate(root.FullName); root.Delete(recursive: true); }
    }
}

internal sealed class TestRenameInteraction : IRenameInteraction
{
    internal bool ConfirmMerge { get; init; }
    internal List<RenameNotice> Notices { get; } = [];
    internal List<FolderRenameConflict> Conflicts { get; } = [];

    public bool ConfirmFolderMerge(FolderRenameConflict conflict, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Conflicts.Add(conflict);
        return ConfirmMerge;
    }

    public void ShowNotice(RenameNotice notice, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Notices.Add(notice);
    }
}

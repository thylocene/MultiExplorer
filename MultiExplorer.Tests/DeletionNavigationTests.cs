namespace MultiExplorer.Tests;

public sealed class DeletionNavigationTests
{
    [Fact]
    public void MultipleSelectedFolders_LeavesTheOpenFolderBeforeDeletion()
    {
        string? parent = ExplorerHost.FindDeletionEscapePath(
            [@"C:\folder2"], [@"C:\folder1", @"C:\folder2"]);

        Assert.Equal(@"C:\", parent);
    }

    [Fact]
    public void NestedSelectedFolders_LeavesTheOutermostDeletedFolder()
    {
        string? parent = ExplorerHost.FindDeletionEscapePath(
            [@"C:\folder1\child\grandchild"],
            [@"C:\folder1\child", @"C:\folder1"]);

        Assert.Equal(@"C:\", parent);
    }

    [Fact]
    public void UnaffectedFolder_DoesNotNavigate()
    {
        string? parent = ExplorerHost.FindDeletionEscapePath(
            [@"C:\anotherFolder"], [@"C:\folder1", @"C:\folder2"]);

        Assert.Null(parent);
    }
}

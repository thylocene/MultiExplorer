namespace MultiExplorer.Tests;

public sealed class FilterOperationPolicyTests
{
    [Theory]
    [InlineData(0, @"C:\Viewed\file.txt", @"C:\Viewed", false)]
    [InlineData(1, @"C:\Viewed\file.txt", @"C:\Viewed", true)]
    [InlineData(2, @"C:\Viewed\file.txt", @"C:\Viewed", true)]
    [InlineData(3, @"C:\Viewed\folder", @"C:\Viewed", true)]
    [InlineData(2, @"C:\Other\file.txt", @"C:\Viewed", false)]
    public void FinishedOperation_ClearsOnlyAnAffectedFilter(
        int kind, string source, string viewedFolder,
        bool expected)
    {
        var request = new FileOperationRequest
        {
            Kind = (FileOperationKind)kind,
            Sources = [source],
        };

        Assert.Equal(expected,
            PanelView.ShouldClearFilterAfterOperation(request, viewedFolder));
    }

    [Fact]
    public void MoveIntoFilteredFolder_ClearsItsFilter()
    {
        var request = new FileOperationRequest
        {
            Kind = FileOperationKind.Move,
            Sources = [@"C:\Other\file.txt"],
            Destination = @"C:\Viewed\",
        };

        Assert.True(PanelView.ShouldClearFilterAfterOperation(
            request, @"C:\Viewed"));
    }
}

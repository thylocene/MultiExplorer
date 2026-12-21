using Xunit;

namespace MultiExplorer.Tests;

public class OperationErrorAggregatorTests
{
    [Fact]
    public void AddError_AddsErrorAndReportsSummary()
    {
        var aggregator = new OperationErrorAggregator("Test operation");
        aggregator.AddError("C:\\file1.txt", "Access denied");
        
        Assert.True(aggregator.HasErrors);
        Assert.Equal(1, aggregator.ErrorCount);
        Assert.Equal("1 test operation item could not be completed", aggregator.GetSummary());
    }

    [Fact]
    public void AddError_DeduplicatesSameReasonSamePath()
    {
        var aggregator = new OperationErrorAggregator("Test operation");
        aggregator.AddError("C:\\file1.txt", "Access denied");
        aggregator.AddError("C:\\file1.txt", "Access denied");
        aggregator.AddError("C:\\file1.txt", "Access denied");
        
        Assert.Equal(1, aggregator.ErrorCount);
        Assert.Equal(3, aggregator.TotalFailures); // Count shows multiplicity
    }

    [Fact]
    public void AddError_TracksMultipleFailures()
    {
        var aggregator = new OperationErrorAggregator("Archive creation");
        aggregator.AddError("C:\\locked.vsidx", "The process cannot access the file");
        aggregator.AddError("C:\\temp\\file.tmp", "The process cannot access the file");
        aggregator.AddError("C:\\readonly.txt", "Access to the path is denied");
        
        Assert.Equal(3, aggregator.ErrorCount);
        Assert.Equal(3, aggregator.TotalFailures);
        Assert.Equal("3 archive creation items could not be completed", aggregator.GetSummary());
    }

    [Fact]
    public void ShouldShowUserNotification_ReturnsTrueForFewErrors()
    {
        var aggregator = new OperationErrorAggregator("Test");
        aggregator.AddError("C:\\file1.txt", "Error");
        aggregator.AddError("C:\\file2.txt", "Error");
        
        Assert.True(aggregator.ShouldShowUserNotification);
    }

    [Fact]
    public void ShouldShowUserNotification_ReturnsFalseForManyErrors()
    {
        var aggregator = new OperationErrorAggregator("Test");
        for (int i = 0; i < 10; i++)
        {
            aggregator.AddError($"C:\\file{i}.txt", "Error");
        }
        
        Assert.False(aggregator.ShouldShowUserNotification);
    }

    [Fact]
    public void GetDetailsForLog_IncludesSuccessAndFailureStats()
    {
        var aggregator = new OperationErrorAggregator("Archive creation");
        for (int i = 0; i < 10; i++)
        {
            aggregator.RecordAttempt();
        }
        for (int i = 0; i < 3; i++)
        {
            aggregator.AddError($"C:\\locked{i}.txt", "File in use");
        }
        
        string details = aggregator.GetDetailsForLog();
        Assert.Contains("3 failed", details);
        Assert.Contains("succeeded", details);
    }

    [Fact]
    public void GetDetailsForLog_GroupsByReason()
    {
        var aggregator = new OperationErrorAggregator("Test");
        aggregator.AddError("C:\\file1.txt", "Access denied");
        aggregator.AddError("C:\\file2.txt", "Access denied");
        aggregator.AddError("C:\\file3.txt", "File in use");
        
        string details = aggregator.GetDetailsForLog();
        // The two most common error should appear first
        int accessDeniedIdx = details.IndexOf("Access denied");
        int fileInUseIdx = details.IndexOf("File in use");
        Assert.True(accessDeniedIdx < fileInUseIdx, "Most common error should appear first");
    }

    [Fact]
    public void NoErrors_ReturnsEmptyStrings()
    {
        var aggregator = new OperationErrorAggregator("Test");
        
        Assert.False(aggregator.HasErrors);
        Assert.Empty(aggregator.GetSummary());
        Assert.Empty(aggregator.GetDetailsForLog());
    }

    [Fact]
    public void GetDetailsForUser_LimitsToMaxItems()
    {
        var aggregator = new OperationErrorAggregator("Test");
        for (int i = 0; i < 10; i++)
        {
            aggregator.AddError($"C:\\file{i}.txt", "Error");
        }
        
        var details = aggregator.GetDetailsForUser(maxItems: 5);
        Assert.Equal(5, details.Count);
    }
}

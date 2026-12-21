# OperationErrorAggregator - Usage Examples

## Basic Usage Pattern

```csharp
// 1. Create an aggregator for your operation
var errors = new OperationErrorAggregator("Archive creation");

// 2. Process items and collect errors
foreach (var item in items)
{
    try
    {
        await ProcessItemAsync(item);
    }
    catch (IOException ex)
    {
        errors.AddError(item, ex.Message);
    }
}

// 3. Report results
if (errors.HasErrors)
{
    AppLog.Warn(null, "Create archive", errors.GetDetailsForLog());
}
```

## Archive Creation Integration (Current Implementation)

### In ArchiveCreationService.cs

```csharp
private async Task CreateCoreAsync(...)
{
    var errorAggregator = new OperationErrorAggregator("Archive creation");
    try
    {
        await CreateCoreAsyncImpl(..., errorAggregator);
    }
    finally
    {
        if (errorAggregator.HasErrors)
        {
            // Log complete error report with grouping and stats
            AppLog.Warn(null, "Create archive", errorAggregator.GetDetailsForLog());
        }
    }
}

private static List<string> CollectEntries(
    string[] roots, string parent, string destination, 
    CancellationToken cancellationToken, 
    OperationErrorAggregator? errorAggregator = null)
{
    // ... enumeration code ...
    try
    {
        FileAttributes attributes = File.GetAttributes(path);
        // ... process file ...
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        // Record error but continue with other files
        errorAggregator?.AddError(path, ex.Message);
    }
}
```

### In ArchiveCreateDialog.cs

```csharp
private async Task CreateArchiveAsync()
{
    // ... validation ...
    
    await _service.CreateAsync(_sources, destination, options, overwrite, progress, cancellationToken);
    CreatedArchivePath = destination;
    
    // Check for errors logged during creation
    var errorMessage = AppLog.TakeLatestUserMessage();
    if (errorMessage?.Severity == LogSeverity.Warn && errorMessage.Context == "Create archive")
    {
        // Show warning about partial failures but still consider it success
        MessageBox.Show(this,
            "Archive created, but some items could not be accessed.\n\n" +
            "Details have been saved to the application log.\n\n" +
            errorMessage.Message.Split('\n')[0],
            "Archive created with warnings",
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
```

## Scenario: File Copying with Error Recovery

Here's how you might extend the system to handle file copy operations:

```csharp
private async Task CopyFilesAsync(List<string> sourceFiles, string targetDirectory)
{
    var errors = new OperationErrorAggregator("File copy");
    int successCount = 0;

    foreach (var sourceFile in sourceFiles)
    {
        try
        {
            string targetFile = Path.Combine(targetDirectory, Path.GetFileName(sourceFile));
            File.Copy(sourceFile, targetFile, overwrite: true);
            successCount++;
            errors.RecordAttempt(); // Track this as an attempt
        }
        catch (UnauthorizedAccessException ex)
        {
            errors.AddError(sourceFile, "Access denied");
        }
        catch (IOException ex) when (ex.Message.Contains("in use"))
        {
            errors.AddError(sourceFile, "File is in use");
        }
        catch (Exception ex)
        {
            errors.AddError(sourceFile, ex.Message);
        }
    }

    // Report results
    if (errors.HasErrors)
    {
        // Log complete details
        AppLog.Warn(null, "Copy files", errors.GetDetailsForLog());
        
        // Show user-appropriate notification
        if (errors.ShouldShowUserNotification)
        {
            // Show specific files that failed
            var details = errors.GetDetailsForUser();
            var message = $"Copied {successCount}/{sourceFiles.Count} files.\n\nFailed:\n" +
                string.Join("\n", details.Select(d => $"• {d.Path}"));
            MessageBox.Show(message, "Copy completed with errors");
        }
        else
        {
            // Too many errors, just show summary
            MessageBox.Show($"{errors.GetSummary()}. See the log for details.", "Copy completed");
        }
    }
}
```

## Scenario: Batch Extraction with Retry Logic

```csharp
private async Task ExtractArchivesAsync(List<string> archivePaths, string targetDirectory)
{
    var errors = new OperationErrorAggregator("Archive extraction");
    
    foreach (var archivePath in archivePaths)
    {
        try
        {
            await ExtractArchiveAsync(archivePath, targetDirectory);
            errors.RecordAttempt();
        }
        catch (UnauthorizedAccessException ex)
        {
            // Likely a permission issue on the target directory
            errors.AddError(archivePath, "Cannot write to target directory");
        }
        catch (InvalidOperationException ex)
        {
            // Corrupted archive or unsupported format
            errors.AddError(archivePath, ex.Message);
        }
        catch (Exception ex)
        {
            errors.AddError(archivePath, ex.Message);
        }
    }
    
    // Report
    if (errors.HasErrors)
    {
        string report = $"Extraction Summary:\n" +
            $"  Succeeded: {errors.SuccessCount}\n" +
            $"  Failed: {errors.TotalFailures}\n" +
            $"  Total: {errors.SuccessCount + errors.TotalFailures}";
        
        AppLog.Warn(null, "Extract archives", 
            report + "\n\n" + errors.GetDetailsForLog());
    }
}
```

## Scenario: Progress Reporting with Live Error Count

```csharp
private async Task ProcessWithProgressAsync(
    List<string> items, 
    IProgress<OperationProgress> progress,
    CancellationToken cancellationToken)
{
    var errors = new OperationErrorAggregator("Batch operation");
    
    for (int i = 0; i < items.Count; i++)
    {
        cancellationToken.ThrowIfCancellationRequested();
        
        try
        {
            await ProcessItemAsync(items[i]);
        }
        catch (Exception ex)
        {
            errors.AddError(items[i], ex.Message);
        }
        
        // Update progress with error count
        progress?.Report(new OperationProgress(
            Message = $"Processing {i + 1} of {items.Count}",
            Percentage = (i + 1) * 100 / items.Count,
            ErrorCount = errors.TotalFailures
        ));
    }
    
    // Final report
    if (errors.HasErrors)
    {
        AppLog.Warn(null, "Batch operation", errors.GetDetailsForLog());
    }
}

public record OperationProgress(string Message, int Percentage, int ErrorCount = 0);
```

## Checking Results After Operation

```csharp
private void HandleOperationResults(OperationErrorAggregator errors)
{
    // Check if anything failed
    if (!errors.HasErrors)
    {
        ShowStatusMessage("Operation completed successfully");
        return;
    }

    // Decide how to present results based on failure count
    if (errors.ShouldShowUserNotification)
    {
        // Few errors: show details in a dialog
        var details = errors.GetDetailsForUser(maxItems: 5);
        var message = string.Join("\n", 
            details.Select(d => $"• {Path.GetFileName(d.Path)}: {d.Reason}"));
        
        if (errors.ErrorCount > 5)
            message += $"\n... and {errors.ErrorCount - 5} more";
        
        MessageBox.Show(message, "Operation completed with errors");
    }
    else
    {
        // Many errors: show summary only
        MessageBox.Show(
            $"{errors.GetSummary()}. See the log for details.",
            "Operation completed");
    }
}
```

## Testing Your Integration

```csharp
[Fact]
public void MyOperation_AggregatesErrorsCorrectly()
{
    var errors = new OperationErrorAggregator("My operation");
    
    // Simulate failures
    errors.AddError("C:\\file1.txt", "Access denied");
    errors.AddError("C:\\file2.txt", "Access denied");
    errors.AddError("C:\\file3.txt", "File locked");
    
    // Verify grouping
    Assert.Equal(3, errors.ErrorCount);
    Assert.True(errors.HasErrors);
    
    // Verify report contains both reasons
    string details = errors.GetDetailsForLog();
    Assert.Contains("Access denied", details);
    Assert.Contains("File locked", details);
    
    // Verify ordering (most common first)
    int accessIdx = details.IndexOf("Access denied");
    int lockIdx = details.IndexOf("File locked");
    Assert.True(accessIdx < lockIdx);
}
```

## Key Takeaways

1. **Create one aggregator per operation** - Each has its own error collection
2. **Call AddError() for each failure** - Don't throw, let the operation continue
3. **Log the complete report** - Use `GetDetailsForLog()` for app.log
4. **Check ShouldShowUserNotification** - To decide between dialog and log
5. **Use GetSummary()** - For brief status messages
6. **Use GetDetailsForUser()** - For dialog content (limited items)

The system handles the complexity of grouping, sorting, and formatting—you just need to collect the errors and decide where to show them.

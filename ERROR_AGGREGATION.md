# Error Aggregation System for Long-Running Operations

## Overview

MultiExplorer now uses an **operation error aggregation system** to handle failures during long-running operations like archive creation, file copying, or other batch operations. This prevents users from being overwhelmed with individual error notifications while ensuring all issues are recorded for troubleshooting.

## Key Features

### 1. **Batched Error Reporting**
Instead of logging and notifying on each individual file failure, errors are collected and summarized:
- **Grouped by failure reason** (e.g., "file is in use", "access denied", "not found")
- **Counted by frequency** (e.g., "3 files had access denied errors")
- **Presented in priority order** (most common failures first)

### 2. **User-Friendly Notification**
Depending on the number of failures:
- **Few errors (< 5)**: Shows specific file paths and reasons in the UI
- **Many errors (≥ 5)**: Shows a summary message and directs user to the application log for details

### 3. **Complete Audit Trail**
All errors are logged with:
- Full file paths that failed
- Specific reasons for each failure
- Count of how many times each error occurred
- Success/failure ratio for the operation

## Implementation Details

### `OperationErrorAggregator` Class

This is the core component that:
1. **Collects errors** during operations via `AddError(path, reason)`
2. **Provides summaries** for user display and logging
3. **Deduplicates** identical errors on the same path
4. **Categorizes** failures by reason to identify patterns

**Key Methods:**
- `AddError(path, reason)` - Record a failure
- `RecordAttempt()` - Count an attempt even if successful
- `GetSummary()` - One-line user-facing message
- `GetDetailsForLog()` - Complete multi-line report for app.log
- `ShouldShowUserNotification` - Determine if a dialog should be shown

### Archive Creation Integration

The `ArchiveCreationService` now:
1. Creates an `OperationErrorAggregator` for each archive operation
2. Collects enumeration errors during the `CollectEntries()` phase
3. Logs the complete error report to app.log if any errors occurred
4. Allows the archive to complete even if some files are inaccessible

**Example Scenario:**
- User archives a folder containing 1000 files
- 3 files are locked by another process (e.g., `.vsidx` files)
- Archive succeeds with the accessible 997 files
- User sees: "Archive created with warnings — see the log for details."
- The log contains details of which 3 files couldn't be accessed

### Dialog Behavior

#### Archive Creation Dialog (`ArchiveCreateDialog`)
When creating an archive with options:
- If errors occurred, shows a warning dialog with the first line of the error details
- Operation is considered successful (archive was created)
- Full details available in app.log

#### Quick Archive (Status Bar Operation)
When creating an archive from a quick command:
- Operation summary updates to "Archive created with warnings — see the log for details."
- No popup needed; status message is visible in the progress window

## Example Error Report in app.log

```
[2026-11-17 14:35:42] [Warn ] Create archive: Archive creation operation completed with 3 failure(s):
  Total: 3 failed, 997 succeeded (of 1000 items)

  The process cannot access the file because it is being used by another process. (3 items):
    - .vs\PatentSearch.slnx\FileContentIndex\0cc47914-ae47-4d60-b11a-4f4f4c3697c4.vsidx
    - .vs\PatentSearch.slnx\FileContentIndex\1a234567-89ab-cdef-0123-456789abcdef.vsidx
    - .vs\PatentSearch.slnx\FileContentIndex\2b345678-90bc-def0-1234-567890bcdef0.vsidx
```

## Usage Pattern

### For Dialog-Based Operations
```csharp
private void ShowArchiveWarnings(OperationErrorAggregator errors)
{
    if (!errors.HasErrors) return;
    
    if (errors.ShouldShowUserNotification)
    {
        // Show dialog with specific files
        var details = errors.GetDetailsForUser();
        MessageBox.Show($"Could not access {details.Count} items:\n" + 
            string.Join("\n", details.Select(d => $"• {d.Path}: {d.Reason}")));
    }
    // Log details either way
    AppLog.Warn(null, "Create archive", errors.GetDetailsForLog());
}
```

### For Background Operations
```csharp
private async Task ProcessFilesAsync(List<string> files)
{
    var errors = new OperationErrorAggregator("File processing");
    
    foreach (var file in files)
    {
        try
        {
            await ProcessFileAsync(file);
            errors.RecordAttempt();
        }
        catch (Exception ex)
        {
            errors.AddError(file, ex.Message);
        }
    }
    
    if (errors.HasErrors)
    {
        AppLog.Warn(null, "File processing", errors.GetDetailsForLog());
        // Show summary in status bar or notification
        ShowStatusMessage(errors.GetSummary());
    }
}
```

## Benefits

1. **Reduced Notification Fatigue** - No dialog spam for bulk operations
2. **Better Diagnostics** - Pattern recognition in app.log shows common issues
3. **Transparent Operations** - Users see success/failure counts
4. **On-Demand Details** - Users can open app.log when they want details
5. **Partial Success** - Operations complete with what was accessible
6. **Audit Trail** - Every error is recorded with context for troubleshooting

## Future Enhancements

1. Add a "View Details" button to error dialogs that opens the relevant section of app.log
2. Create an in-app error viewer showing grouped/filterable errors
3. Implement error recovery suggestions (e.g., "Close the app to unlock files")
4. Add operation history with error statistics
5. Support for async error collection (e.g., from cloud/network operations)

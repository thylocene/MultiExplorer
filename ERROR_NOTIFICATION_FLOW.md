# Error Notification Flow Diagram & Reference

## User Workflow

### Archive Creation with Mixed Success

```
User selects 1000 files and creates archive
         ↓
     [Archive Creation Service]
     CollectEntries() with OperationErrorAggregator
         ↓
     Files enumerated:
     ✓ 997 accessible
     ✗ 3 locked by other processes
         ↓
     CreateCoreAsync() catches errors
     and logs: "Archive creation operation completed with 3 failure(s)"
         ↓
     Archive succeeds with 997 files
         ↓
     Dialog checks for logged errors
     Shows: "Archive created with warnings — see the log for details."
         ↓
     User can open app.log to see:
     - Which 3 files failed
     - Why (locked by another process)
     - Success/failure ratio
```

## Error Collection Flow

```
Operation Starts
       ↓
   Try Process Item
       ↓
   ├─ Success? → errors.RecordAttempt()
   │
   └─ Failure? → errors.AddError(path, reason)
                 Continue with next item
       ↓
   All Items Processed
       ↓
   if (errors.HasErrors)
   {
      AppLog.Warn("Context", errors.GetDetailsForLog());
      
      if (errors.ShouldShowUserNotification)  // < 5 errors
         → Show Dialog with specific files
      else                                    // ≥ 5 errors
         → Show summary: "5+ items failed"
   }
```

## Error Deduplication

### Before: Every error logged separately
```
app.log:
[Warn] Create archive: File locked: C:\project\.vs\FileContentIndex\abc.vsidx
[Warn] Create archive: File locked: C:\project\.vs\FileContentIndex\def.vsidx
[Warn] Create archive: File locked: C:\project\.vs\FileContentIndex\ghi.vsidx
(50 times total)
```

### After: Errors grouped and counted
```
app.log:
[Warn] Create archive: Archive creation operation completed with 3 failure(s):
  Total: 3 failed, 997 succeeded (of 1000 items)
  
  The process cannot access the file because it is being used by another process. (3 items):
    - C:\project\.vs\FileContentIndex\0cc47914-ae47-4d60-b11a-4f4f4c3697c4.vsidx
    - C:\project\.vs\FileContentIndex\1a234567-89ab-cdef-0123-456789abcdef.vsidx
    - C:\project\.vs\FileContentIndex\2b345678-90bc-def0-1234-567890bcdef0.vsidx
```

## Notification Strategy by Error Count

### 1-4 Errors: Show Dialog
```
┌─────────────────────────────────────────┐
│ Archive created with warnings           │
├─────────────────────────────────────────┤
│ Archive creation operation completed    │
│ with 3 failure(s):                      │
│ Total: 3 failed, 997 succeeded          │
│                                         │
│ The process cannot access the file     │
│ because it is being used by another    │
│ process. (3 items):                    │
│ - C:\locked1.vsidx                     │
│ - C:\locked2.vsidx                     │
│ - C:\locked3.vsidx                     │
│                                         │
│                            [OK]         │
└─────────────────────────────────────────┘
```

### 5+ Errors: Show Summary Only
```
Archive created with warnings — see the log for details.

(Log file contains full breakdown)
```

## Error Grouping

Errors grouped by **reason**, then sorted by frequency:

```
Archive creation operation completed with 15 failure(s):
Total: 15 failed, 985 succeeded (of 1000 items)

The process cannot access the file (10 items):  ← Most common
  - file1.vsidx
  - file2.vsidx
  ... (8 more)

Access to the path is denied (3 items):         ← Second most common
  - readonly_file.txt
  - protected_file.sys
  - locked_config.ini

Path not found (2 items):                       ← Least common
  - deleted_file.tmp
  - missing.tmp
```

This grouping helps users quickly identify the root cause:
- **10 file-in-use errors**: "Close the IDE"
- **3 access denied**: "Check file permissions"
- **2 path not found**: "Files were deleted"

## Integration Points

### 1. ArchiveCreationService.cs
```
CollectEntries() 
  └─ Catch IOException/UnauthorizedAccessException
     └─ Call errorAggregator.AddError(path, reason)

CreateCoreAsync()
  └─ Create aggregator
  └─ Call CreateCoreAsyncImpl with aggregator
  └─ Finally: Log aggregator.GetDetailsForLog()
```

### 2. ArchiveCreateDialog.cs
```
CreateArchiveAsync()
  └─ Call _service.CreateAsync()
  └─ Check AppLog.TakeLatestUserMessage()
  └─ If Warn + "Create archive"
     └─ Show dialog with error.Message
```

### 3. PanelView.Compression.cs
```
CreateQuickArchiveAsync()
  └─ Call _service.CreateAsync()
  └─ Check AppLog.TakeLatestUserMessage()
  └─ If Warn + "Create archive"
     └─ Set window.Complete("warnings — see log")
```

## Success Metrics

### Before Implementation
- ❌ User unaware of issues
- ❌ Errors only in log (passive notification)
- ❌ 50 identical log entries for 50 file-in-use errors
- ❌ No indication of success rate

### After Implementation
- ✅ User gets immediate feedback ("created with warnings")
- ✅ Clear summary in dialog or status bar
- ✅ Grouped errors show patterns
- ✅ Success/failure ratio visible
- ✅ Details available on demand (log)
- ✅ No dialog spam for bulk failures
- ✅ Partial success acceptable

## Example Scenarios

### Scenario 1: Few Locked Files (3 out of 1000)
```
1. User creates archive
2. 997 files included, 3 locked
3. Operation completes
4. Dialog shows: "Archive created with warnings"
5. Dialog lists the 3 locked files
6. User knows exactly what wasn't included
```

### Scenario 2: Permission Issue (Affects all files)
```
1. User tries to archive system folder
2. All 1000 files get "Access denied"
3. Operation completes with 0 files included
4. Dialog shows: "1000 archive creation items could not be completed"
5. User directed to log for details
6. No notification spam (not 1000 dialogs!)
```

### Scenario 3: Successful Archive (All files accessible)
```
1. User creates archive of normal folder
2. All 1000 files included
3. Operation completes silently
4. No notification (expected behavior)
5. Archive created successfully
```

## Configuration

Currently hardcoded thresholds (can be made configurable):

```csharp
private const int SummaryThreshold = 5;  // Show dialog for < 5 errors
                                          // Show summary for ≥ 5 errors
```

To adjust: Modify `OperationErrorAggregator.cs`

## Performance Impact

- **Memory**: One `ConcurrentDictionary` per operation (minimal)
- **CPU**: O(n) for grouping/sorting (only on completion, not during enumeration)
- **Latency**: Added overhead only appears in error reports, not in success path

## Thread Safety

- Uses `ConcurrentDictionary` for thread-safe error collection
- Uses `Interlocked.Increment()` for atomic counters
- Safe to call from multiple threads
- No locks needed (non-blocking)

## Debug Output Example

```
[Diagnostic] OperationErrorAggregator created for "Archive creation"
[Diagnostic] Added error: C:\file1.txt -> "Access denied"
[Diagnostic] Added error: C:\file2.txt -> "Access denied"
[Diagnostic] Added error: C:\file3.txt -> "File in use"
[Diagnostic] Operation complete: 3 failures, 997 successes
[Diagnostic] Error summary: "3 archive creation items could not be completed"
```

## Next Steps

1. **Monitor in production**: Collect feedback on error messages
2. **Gather telemetry**: Which errors are most common?
3. **Refine thresholds**: Is 5 the right threshold?
4. **Add recovery suggestions**: "Close Visual Studio to free locked files"
5. **Extend to other operations**: Copy, move, extract, etc.

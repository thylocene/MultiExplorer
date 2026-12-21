using System.Collections.Concurrent;
using System.Text;

namespace MultiExplorer;

/// <summary>
/// Aggregates errors from long-running operations (archive creation, file copying, etc.)
/// without overwhelming the user with individual error notifications.
/// 
/// Usage:
/// 1. Create an aggregator for your operation
/// 2. Call AddError() for each failure
/// 3. Call GetSummary() to show a brief notification
/// 4. Call GetDetailsForLog() to include complete details in app.log
/// </summary>
internal sealed class OperationErrorAggregator
{
    private sealed record ErrorInfo(string Path, string Reason, int Count = 1);

    private readonly ConcurrentDictionary<string, ErrorInfo> _errors = new();
    private readonly string _operationName;
    private int _totalAttempts;

    /// <summary>Minimum number of failures before showing a summary instead of individual error dialogs.</summary>
    private const int SummaryThreshold = 5;

    public OperationErrorAggregator(string operationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);
        _operationName = operationName;
    }

    /// <summary>Record a failure. Identical reasons for the same path are deduplicated.</summary>
    public void AddError(string path, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Interlocked.Increment(ref _totalAttempts);
        string key = $"{path}:{reason}";
        _errors.AddOrUpdate(key,
            new ErrorInfo(path, reason, 1),
            (_, existing) => existing with { Count = existing.Count + 1 });
    }

    /// <summary>Record an attempt even if it succeeded, for calculating success rates.</summary>
    public void RecordAttempt()
    {
        Interlocked.Increment(ref _totalAttempts);
    }

    public bool HasErrors => !_errors.IsEmpty;

    public int ErrorCount => _errors.Count;

    public int TotalFailures => _errors.Values.Sum(e => e.Count);

    public int SuccessCount => Math.Max(0, _totalAttempts - TotalFailures);

    /// <summary>
    /// Return a one-line user-facing summary suitable for status bar or message box.
    /// Example: "3 files could not be accessed" or "5 items had errors"
    /// </summary>
    public string GetSummary()
    {
        if (!HasErrors) return string.Empty;
        return ErrorCount == 1
            ? $"1 {_operationName.ToLowerInvariant()} item could not be completed"
            : $"{ErrorCount} {_operationName.ToLowerInvariant()} items could not be completed";
    }

    /// <summary>
    /// Return a detailed report suitable for the app.log file.
    /// Includes all paths, reasons, and counts in a readable format.
    /// </summary>
    public string GetDetailsForLog()
    {
        if (!HasErrors) return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine($"{_operationName} operation completed with {ErrorCount} failure(s):");
        sb.AppendLine($"  Total: {TotalFailures} failed, {SuccessCount} succeeded (of {_totalAttempts} items)");
        sb.AppendLine();

        // Group by reason to show patterns
        var byReason = _errors.Values
            .GroupBy(e => e.Reason)
            .OrderByDescending(g => g.Sum(e => e.Count))
            .ToList();

        foreach (var reasonGroup in byReason)
        {
            int totalForReason = reasonGroup.Sum(e => e.Count);
            sb.AppendLine($"  {reasonGroup.Key} ({totalForReason} items):");
            foreach (var error in reasonGroup.OrderByDescending(e => e.Count).Take(10))
            {
                sb.AppendLine($"    - {error.Path}" + (error.Count > 1 ? $" (occurred {error.Count} times)" : ""));
            }
            if (reasonGroup.Count() > 10)
            {
                sb.AppendLine($"    ... and {reasonGroup.Count() - 10} more");
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }

    /// <summary>
    /// Determine how to present errors to the user.
    /// Returns true if errors should be shown via dialog/notification,
    /// false if they should only be logged (too many to show individually).
    /// </summary>
    public bool ShouldShowUserNotification => ErrorCount < SummaryThreshold;

    /// <summary>Get a list of errors for detailed display (first 5-10).</summary>
    public IReadOnlyList<(string Path, string Reason)> GetDetailsForUser(int maxItems = 5)
    {
        return _errors.Values
            .OrderByDescending(e => e.Count)
            .Take(maxItems)
            .Select(e => (e.Path, e.Reason))
            .ToList();
    }
}

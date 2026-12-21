using System.Diagnostics;

namespace MultiExplorer;

internal sealed record ArchiveLoadingProgress(int? Percentage, int EntriesRead, string? CurrentItem);

internal sealed class ArchiveLoadingReporter(IProgress<ArchiveLoadingProgress>? progress)
{
    private int _percentage = -1;
    private int _entries;
    private string? _current;
    private long _lastReport;
    private readonly object _reportGate = new();

    internal void EntryRead(int count, string? item)
    {
        Volatile.Write(ref _entries, count);
        Volatile.Write(ref _current, item);
        Report();
    }

    internal void PercentageRead(int percentage)
    {
        Volatile.Write(ref _percentage, Math.Max(Volatile.Read(ref _percentage), Math.Clamp(percentage, 0, 99)));
        Report();
    }

    internal void Complete()
    {
        Volatile.Write(ref _percentage, 100);
        Report(force: true);
    }

    private void Report(bool force = false)
    {
        if (progress is null) return;
        lock (_reportGate)
        {
            if (!force && _lastReport != 0 && Stopwatch.GetElapsedTime(_lastReport).TotalMilliseconds < 100) return;
            _lastReport = Stopwatch.GetTimestamp();
            int percentage = Volatile.Read(ref _percentage);
            progress.Report(new(percentage < 0 ? null : percentage, Volatile.Read(ref _entries), Volatile.Read(ref _current)));
        }
    }
}
